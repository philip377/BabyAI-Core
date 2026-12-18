# Test-only transport between the in-memory MSAA fixture and the .NET baseline store.
param([Parameter(Mandatory)][guid]$SessionId,[ValidateSet(32,64)][int]$ExpectedBits=([IntPtr]::Size*8),
      [string]$TestRoot,[switch]$RevokeTab,[long]$DeadlineUtcTicks,[IO.Stream]$BridgeSource)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$null=& (Join-Path $PSScriptRoot 'ginger-product-row-read-smoke.ps1')
if([IntPtr]::Size*8 -ne $ExpectedBits){throw 'Wrong test host architecture'}
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
$start=$source.IndexOf('function Read-GingerBaselinePacket(', [StringComparison]::Ordinal)
$end=$source.IndexOf('function Open-GingerPriceList(', [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing packet encoder'}
$encoder=$source.Substring($start,$end-$start).Replace('[GingerMenuAccess+BaselineTabSession]','[Fixture+BaselineTabSession]')
if($encoder -match 'Get-Process|GingerMenuAccess|DllImport|SendInput|Add-Type|Start-Process'){throw 'Unexpected desktop dependency'}
. ([scriptblock]::Create($encoder))

$created=[DateTime]::FromFileTimeUtc(123).Ticks
if($RevokeTab){
    & (Join-Path $PSScriptRoot 'ginger-baseline-tab-smoke.ps1') -SessionId $SessionId -TestRoot $TestRoot -RevokeTab -DeadlineUtcTicks $DeadlineUtcTicks -BridgeSource $BridgeSource
    return
}
function Invoke-SyntheticPacket([string]$Fault,[string]$At) {
    [Fixture]::SetUpWideTable()
    [Fixture]::SetPacketRow()
    $stages=[Collections.Generic.List[string]]::new()
    $expectedStart=$created
    if($Fault -eq 'native-start'){$expectedStart++}
    $inspect=[Func[string,object[]]]{
        param($stage)
        $stages.Add($stage)
        $state=@{
            SessionId=$SessionId;ProcessId=[uint32]5;StartedUtcTicks=$expectedStart
            MainHandle=[long]1;TableHandle=[long]2;TabStatus='new_matching_tab_visually_selected'
            LockHeld=$true;StopRequested=$false;CanMatch=$false;CanWrite=$false
        }
        if($stage -ceq $At){
            switch($Fault){
                'session' {$state.SessionId=[guid]::NewGuid()}
                'process' {$state.ProcessId=[uint32]6}
                'start' {$state.StartedUtcTicks++}
                'window' {$state.MainHandle=[long]11}
                'table' {$state.TableHandle=[long]12}
                'tab' {$state.TabStatus='unknown'}
                'lock' {$state.LockHeld=$false}
                'stop' {$state.StopRequested=$true}
                'permission' {$state.CanMatch=$true}
                'write' {$state.CanWrite=$true}
                'unknown' {$state.Unexpected=$true}
                'string' {$state.StopRequested='false'}
                'integer' {$state.LockHeld=1}
                'missing' {$state.Remove('StopRequested')}
                'extra' {'extra output'}
                'null' {return $null}
                'error' {throw 'Inspection failed'}
                'memory' {[Fixture]::BudgetExhausted=$true}
                'focus' {[Fixture]::FocusLost=$true}
                'native-table' {[Fixture]::OtherTable=$true}
                'deadline' {
                    while([DateTime]::UtcNow.Ticks -lt $deadline){Start-Sleep -Milliseconds 10}
                }
            }
        }
        return $state
    }
    $deadline=[DateTime]::UtcNow.AddSeconds(60).Ticks
    if($Fault -eq 'deadline'){$deadline=[DateTime]::UtcNow.AddSeconds(1).Ticks}
    $reader=[Fixture+BaselineReader]::new($SessionId,5,$expectedStart,1,2,'1','S',500,$deadline,$inspect)
    $result=[Collections.Generic.List[string]]::new()
    $failed=$false
    # Isolate low-level callback failures. Only a verified tab session can use the production encoder.
    $encode=[Func[object,string]]{param($payload) return 'synthetic'}
    try { $reader.ReadPacket($encode) | ForEach-Object {$result.Add($_)} }
    catch {
        if(!$Fault){throw}
        $failed=$true
    }
    $reads=[Fixture]::valuesRead
    $samples=$stages.Count
    $repeated=$false
    try { $null=$reader.ReadPacket($encode); $repeated=$true }catch{}
    if($repeated -or $samples -ne $stages.Count -or $reads -ne [Fixture]::valuesRead -or
       [Fixture]::Fetches -gt 2 -or [Fixture]::Selects -ne 0){throw 'Repeated read or unexpected input'}
    if($Fault){
        if(!$failed -or $result.Count -ne 0 -or !$stages.Contains($At)){throw "Packet guard failed: $Fault at $At"}
        if($At -eq 'product_1_document' -and $reads -ne 0){throw 'Read before owner confirmation'}
        if($At -eq 'product_2_document' -and $reads -ne 1500){throw "Read after $Fault"}
        if($Fault -eq 'native-table' -and [Fixture]::Fetches -ne 1){throw 'Fetched rows from another table'}
        return
    }
    if($result.Count -ne 1 -or $reads -ne 3000 -or [Fixture]::Fetches -ne 2 -or
       [Fixture]::CapacitySamples -lt $samples -or $stages[$samples-1] -cne 'baseline_release'){
        throw 'Incomplete packet or missing capacity checks'
    }
    return $result[0]
}
foreach($fault in @('session','process','start','window','table','tab','lock','stop','permission','string',
        'write','unknown','integer','missing','extra','null','error','memory','focus','native-table')){
    Invoke-SyntheticPacket $fault 'product_2_document'
}
Invoke-SyntheticPacket 'native-start' 'product_1_document'
Invoke-SyntheticPacket 'deadline' 'product_1_document'
foreach($stage in @('product_1_document','product_1_table','product_1_rows','product_1_cells','product_1_recheck',
        'product_2_table','product_2_rows','product_2_cells','product_2_recheck','product_compare','product_done',
        'baseline_check','baseline_encode','baseline_release')){
    Invoke-SyntheticPacket 'stop' $stage
}
$null=Invoke-SyntheticPacket '' ''
& (Join-Path $PSScriptRoot 'ginger-baseline-tab-smoke.ps1') -SessionId $SessionId -TestRoot $TestRoot -DeadlineUtcTicks $DeadlineUtcTicks -BridgeSource $BridgeSource
