# Windows PowerShell test child. No production navigation or desktop entry points.
param([Parameter(Mandatory)][ValidateSet('Read','Switch','Unicode','Stall','Partial','Error','Whitespace','EarlyExit','Parser','Guards','UnverifiedExit')]
      [string]$Scenario,[Parameter(Mandatory)][ValidateSet(32,64)][int]$ExpectedBits)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
try {
    if([IntPtr]::Size*8 -ne $ExpectedBits){throw 'Wrong test host'}
    if($Scenario -eq 'Guards'){
        & (Join-Path $PSScriptRoot 'ginger-baseline-reader-guards.ps1')
        return
    }
    if($Scenario -eq 'Parser'){
        & (Join-Path $PSScriptRoot 'ginger-baseline-input-smoke.ps1')
        return
    }
    if($Scenario -eq 'Stall'){Start-Sleep -Seconds 30;exit 3}
    if($Scenario -eq 'EarlyExit'){exit 4}
    . (Join-Path $PSScriptRoot '../scripts/windows/ginger-baseline-input.ps1')
    $stream=[Console]::OpenStandardInput()
    try {
        if($Scenario -in @('Read','Switch')){
            # The standalone guard cases get a separate synthetic id. Only the
            # production reader consumes the actual request from the parent.
            & (Join-Path $PSScriptRoot 'ginger-baseline-packet-smoke.ps1') -SessionId ([guid]::NewGuid()) -ExpectedBits $ExpectedBits -BridgeSource $stream -RevokeTab:($Scenario -eq 'Switch')
            return
        }
        $request=[GingerBaselineInput]::Read($stream)
    }finally{$stream.Dispose()}
    $rejected=$false
    try {$null=[GingerBaselineInput]::Read([IO.Stream]::Null)}catch{$rejected=$true}
    if(!$rejected){throw 'Reused process'}
    if($Scenario -eq 'UnverifiedExit'){exit 42}
    if($Scenario -eq 'Partial'){[Console]::Out.Write('partial');Start-Sleep -Seconds 30;exit 5}
    if($Scenario -eq 'Whitespace'){
        [Console]::Error.Write(' ')
        [Console]::Out.Write('{}')
        exit 0
    }
    if($Scenario -eq 'Error'){
        [Console]::Error.Write($request.DocumentNumber)
        [Console]::Out.Write($request.SupplierName)
        exit 0
    }
    if($Scenario -eq 'Unicode'){
        $wide=([char]0x4E00).ToString()
        $prefix='synthetic-hidden-'+[char]0x42F+[char]::ConvertFromUtf32(0x1F338)
        if($request.SessionRoot -cne ('X:\'+(($wide*204+'\')*4)+$wide*201) -or
           $request.DocumentNumber -cne ($prefix+$wide*(512-$prefix.Length)) -or
           $request.SupplierName -cne ($wide*512) -or $request.RowCount -ne 1 -or
           $request.ProcessId -ne 5 -or $request.StartedUtcTicks -ne 123 -or
           $request.MainHandle -ne 42 -or $request.TableHandle -ne 43 -or
           $request.SessionId.ToString('N') -cne '112233445566778899aabbccddeeff00'){throw 'Changed frame'}
        [Console]::Out.Write('received')
        return
    }
    throw 'Unexpected scenario'
}catch{
    [Console]::Error.Write('Synthetic baseline failed')
    exit 1
}
