# Exercise only the preparation function, with an in-memory substitute for the Windows driver.
$ErrorActionPreference = 'Stop'
class GingerMenuAccess {
    static [object] $Active
    static [object] $Prices
    static [object] $Opened
    static [int] $Selects
    static [bool] $Visible
    static [int] $Menus
    static [bool] PricesVisible($window,$ownerId) { return [GingerMenuAccess]::Visible }
    static [int] $Opens
    static [object] ReadDocumentIdentity($window,$ownerId) {
        if ($null -eq [GingerMenuAccess]::Active) { throw 'Document identity unavailable' }
        return [GingerMenuAccess]::Active
    }
    static [object] ReadPrices($window,$ownerId) { return [GingerMenuAccess]::Prices }
    static [object] SelectPrice($window,$ownerId,$snapshot,$number,$confirmed) {
        if (!$confirmed -or $number -cne 'S1') { throw 'Unexpected selection' }
        [GingerMenuAccess]::Selects++
        $snapshot.Rows[0].Selected=$true
        $snapshot.Rows[0].SupplierFocused=$true
        return $snapshot
    }
    static [void] OpenSelectedPrice($window,$ownerId,$snapshot,$number,$confirmed) {
        if (!$confirmed -or $number -cne 'S1') { throw 'Unexpected dispatch' }
        [GingerMenuAccess]::Opens++
    }
    static [object] ReadPriceDocument($window,$ownerId) { return [GingerMenuAccess]::Opened }
}
$path=Join-Path $PSScriptRoot '../scripts/windows/ginger-desktop-step.ps1'
$ast=[Management.Automation.Language.Parser]::ParseFile((Resolve-Path $path),[ref]$null,[ref]$null)
$fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-PreparationDocument'},$true)
. ([scriptblock]::Create($fn.Extent.Text))
$openPriceList = { param($window,$ownerId,$actions) [GingerMenuAccess]::Menus++; [GingerMenuAccess]::Visible=$true }
foreach($case in 'active','selected','unknown','duplicate','unfocused','changed','no-permission','remembered','old-process','wrong-supplier','shell','empty-included'){
    [GingerMenuAccess]::Visible=$case -ne 'shell'
    [GingerMenuAccess]::Menus=0
    $row=[pscustomobject]@{ Number='S1'; Supplier='Synthetic'; Selected=$true; Included=$true; SupplierFocused=$case -ne 'unfocused' }
    $doc=[pscustomobject]@{Number='S1'; Supplier='Synthetic'}
    [GingerMenuAccess]::Active=if($case -eq 'active'){$doc}
    [GingerMenuAccess]::Opened=if($case -eq 'changed'){@{Number='S2'; Supplier='Synthetic'}}else{$doc}
    if($case -in 'shell','empty-included'){$row.Selected=$false;$row.SupplierFocused=$false}
    if($case -eq 'empty-included'){$row.Included=$false}
    $recent=$null
    if($case -in 'remembered','old-process','wrong-supplier'){
        $row.Selected=$false
        $row.SupplierFocused=$false
        $recent=@{Process=2;Document='S1';Supplier='Synthetic'}
        if($case -eq 'old-process'){$recent.Process=3}
        if($case -eq 'wrong-supplier'){$recent.Supplier='Foreign'}
    }
    [GingerMenuAccess]::Selects=0
    $rows=@($row)
    if($case -eq 'unknown'){$rows=@()}
    if($case -eq 'duplicate'){$rows=@($row,$row)}
    [GingerMenuAccess]::Prices=@{Rows=$rows}
    [GingerMenuAccess]::Opens=0
    $opening=$false
    $result=$null
    $failed=$false
    try {$result=Get-PreparationDocument 1 2 ($case -ne 'no-permission') ([ref]$opening) $recent} catch {$failed=$true}
    $ok=$case -in 'active','selected','remembered','unfocused','shell'
    $expectedOpens=[int]($case -in 'selected','changed','remembered','unfocused','shell')
    if([GingerMenuAccess]::Menus -ne [int]($case -eq 'shell')){throw "Unexpected menu dispatch: $case"}
    if([GingerMenuAccess]::Selects -ne [int]($case -in 'remembered','unfocused','shell') -or $failed -eq $ok -or ($ok -and $result.Number -cne 'S1') -or
       [GingerMenuAccess]::Opens -ne $expectedOpens -or [int]$opening -ne $expectedOpens){throw "Failed synthetic case: $case"}
}
'PASS: 12 synthetic document preparation cases'