# Run the real frame -> factory -> encoder -> release flow without loading a
# native window type. Only the compiled Fixture and synthetic OCR may supply data.
param([Parameter(Mandatory)][IO.Stream]$Source,[Parameter(Mandatory)]$Recognizer,[switch]$Switched)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if($Recognizer -isnot [SyntheticTabOcr] -or ('GingerMenuAccess' -as [type]) -or
   $null -eq [Fixture]::DrawTab -or $null -eq ('Fixture+BaselineTabSession' -as [type])){
    throw 'Expected only synthetic dependencies'
}
$base=Join-Path $PSScriptRoot '../scripts/windows'
$factory=[IO.File]::ReadAllText((Join-Path $base 'ginger-baseline-window.ps1'))
$reader=[IO.File]::ReadAllText((Join-Path $base 'ginger-baseline-reader.ps1'))
# The real converter and the substituted recognizer were already loaded by
# ginger-baseline-tab-smoke. Do not let the factory compile a real OCR engine.
foreach($helper in 'ginger-tab-imaging.ps1','ginger-tab-ocr.ps1'){
    $line=". (Join-Path $([char]36)PSScriptRoot '$helper')"
    if(!$factory.Contains($line)){throw 'Unknown factory import'}
    $factory=$factory.Replace($line,'')
}
$fixture=@{count=0;folder=$null;id=$null}
$guard=@'
$tempRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
if($ProcessId -ne 5 -or $StartedUtcTicks -ne [DateTime]::FromFileTimeUtc(123).Ticks -or
   $MainHandle -ne 1 -or $TableHandle -ne 2 -or $DocumentNumber -cne '1' -or
   $SupplierName -cne 'S' -or $RowCount -ne 500 -or
   [IO.Path]::GetDirectoryName($SessionRoot) -ine $tempRoot -or
   [IO.Path]::GetFileName($SessionRoot) -notlike 'unix-baseline-test-*'){
    throw 'Only the disposable test reservation is allowed'
}
$fixture.count++
$fixture.folder=Join-Path $SessionRoot $SessionId.ToString('N')
$fixture.id=$SessionId
'@
$marker='$images=[GingerTabImageSource]::new('
if(!$factory.Contains($marker)){throw 'Missing factory binding'}
$factory=$factory.Replace($marker,$guard+[Environment]::NewLine+$marker).Replace('[GingerTabOcr]::ReadPng','$Recognizer.ReadPng')
foreach($part in @($factory,$reader)){
    $bound=$part.Replace('GingerMenuAccess+BaselineTabSession','Fixture+BaselineTabSession')
    if($bound -match 'GingerMenuAccess|GingerTabOcr|Add-Type|Start-Process|Get-Process|DllImport|SendInput|Invoke-Expression|\$PSScriptRoot'){
        throw 'Unexpected desktop dependency'
    }
    . ([scriptblock]::Create($bound))
}
$received=[Collections.Generic.List[object]]::new()
$failure=$null
try {Invoke-GingerBaselineRead -Source $Source *>&1 | ForEach-Object {$received.Add($_)}}
catch {$failure=$_.Exception.Message}
if($fixture.count -ne 1 -or $Recognizer.Alive -or $Recognizer.Calls -ne 3 -or $Recognizer.Limits -ne 3 -or
   [Fixture]::DcReleases -ne [Fixture]::DcGranted -or [Fixture]::Selects -ne 0){
    throw 'Incorrect bridge lifetime'
}
# Exclusive reader.lock must already be closed, including on a switched tab.
$entries=[IO.Directory]::GetFileSystemEntries($fixture.folder)
if($entries.Length -ne 1 -or [IO.Path]::GetFileName($entries[0]) -cne 'reader.lock' -or
   [guid]::new([IO.File]::ReadAllBytes($entries[0])) -ne $fixture.id){throw 'Unexpected session files'}
$second=[IO.MemoryStream]::new([byte[]](1,2,3))
try {
    $rejected=$false
    try {Invoke-GingerBaselineRead -Source $second *>&1 | ForEach-Object {$received.Add($_)}}
    catch {$rejected=$_.Exception.Message -ceq 'Ginger baseline read failed'}
    if(!$rejected -or $second.Position -ne 0 -or $fixture.count -ne 1){throw 'Second request was consumed'}
}finally{$second.Dispose()}
if($Switched){
    if($failure -cne 'Ginger baseline read failed' -or $received.Count -ne 0 -or [Fixture]::valuesRead -ne 1500){
        throw 'Unexpected response after switch'
    }
    return
}
if($null -ne $failure -or $received.Count -ne 1 -or $received[0] -isnot [string] -or
   [Fixture]::valuesRead -ne 3000 -or [Fixture]::Fetches -ne 2 -or [Fixture]::BitCopies -lt 210){
    throw 'Incomplete bridge read'
}
return $received[0]
