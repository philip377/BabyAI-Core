# Test-only transport between the in-memory MSAA fixture and the .NET baseline store.
param([Parameter(Mandatory)][guid]$SessionId)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$null=& (Join-Path $PSScriptRoot 'ginger-product-row-read-smoke.ps1')
[Fixture]::SetUpWideTable()
$sample=[Fixture]::ReadProductBaseline([IntPtr]1,[uint32]5,'1','S',500,
    [Func[string,object[]]]{param($stage) return $true})
ConvertTo-Json -Depth 10 -Compress -InputObject ([ordered]@{
    sessionId=$SessionId.ToString('N')
    processId=5
    started=[long]9000000001
    mainHandle=1
    snapshot=$sample
})
