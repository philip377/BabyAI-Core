# Static checks only. Never import the adapter or instantiate WinRT.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$scripts=Join-Path $PSScriptRoot '../scripts/windows'
$desktop=Join-Path $PSScriptRoot '../desktop/BabyAI.Desktop'
$name='ginger-tab-ocr.ps1'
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
    '\$env:|\$PSScriptRoot|[a-z]:[\\/]|ginger-(?:windows-ocr|new-matching-tab|navigation)\.ps1')){
    if($source -match $forbidden){throw "Unexpected OCR dependency or output: $forbidden"}
}
[xml]$project=[IO.File]::ReadAllText((Join-Path $desktop 'BabyAI.Desktop.csproj'))
$entries=@(foreach($node in $project.SelectNodes('/Project/ItemGroup/Content')){
    foreach($part in $node.GetAttribute('Include').Split(';')){
        if($part.Trim().Replace('/','\') -ieq ('..\..\scripts\windows\'+$name)){$node}
    }
})
if($entries.Count -ne 1 -or $entries[0].Link -cne 'Ginger\%(Filename)%(Extension)' -or
   $entries[0].CopyToOutputDirectory -cne 'PreserveNewest' -or
   $entries[0].CopyToPublishDirectory -cne 'PreserveNewest'){
    throw 'Memory OCR helper must have one Ginger build and publish binding'
}
# The current release intentionally keeps the new adapter out of live paths.
$callers=@(Get-ChildItem -LiteralPath $scripts -File | Where-Object {
    $_.Name -ne $name -and $_.Name -match '^ginger-.*\.(ps1|py)$'
})+@(Get-ChildItem -LiteralPath $desktop -File -Filter '*.cs')
foreach($file in $callers){
    if([IO.File]::ReadAllText($file.FullName) -match [regex]::Escape($name)){
        throw "Unexpected live reference to memory OCR in $($file.Name)"
    }
}
Write-Output 'PASS: static memory OCR boundaries, isolation and packaging'
