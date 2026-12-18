# Library for a single reserved read in an isolated Windows PowerShell process.
# The caller owns the session and must dispose it, including on failure.
function New-GingerBaselineTabSession {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][guid]$SessionId,
        [Parameter(Mandatory)][string]$SessionRoot,
        [Parameter(Mandatory)][uint32]$ProcessId,
        [Parameter(Mandatory)][long]$StartedUtcTicks,
        [Parameter(Mandatory)][long]$MainHandle,
        [Parameter(Mandatory)][long]$TableHandle,
        [Parameter(Mandatory)][string]$DocumentNumber,
        [Parameter(Mandatory)][string]$SupplierName,
        [Parameter(Mandatory)][int]$RowCount,
        [Parameter(Mandatory)][long]$DeadlineUtcTicks
    )
    $ErrorActionPreference='Stop'
    if($null -eq ('GingerMenuAccess+BaselineTabSession' -as [type])){throw 'Missing baseline reader'}
    . (Join-Path $PSScriptRoot 'ginger-tab-imaging.ps1')
    . (Join-Path $PSScriptRoot 'ginger-tab-ocr.ps1')
    $images=[GingerTabImageSource]::new([GingerTabOcr]::ReadPng,4096,$DeadlineUtcTicks,15000)
    [GingerMenuAccess+BaselineTabSession]::new(
        $SessionId,$SessionRoot,$ProcessId,$StartedUtcTicks,$MainHandle,$TableHandle,
        $DocumentNumber,$SupplierName,$RowCount,$DeadlineUtcTicks,$images.ReadBoundPixels,$images.ReadLabel)
}
