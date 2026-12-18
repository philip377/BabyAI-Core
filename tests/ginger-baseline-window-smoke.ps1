# Construct the actual factory with dummy identities and a temporary reservation.
# No calls to Reader, desktop functions, WinRT or the OCR delegate are permitted.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$scripts=Join-Path $PSScriptRoot '../scripts/windows'
. (Join-Path $scripts 'ginger-baseline-window.ps1')
$id=[guid]::NewGuid()
$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$name='unix-window-test-'+$id.ToString('N')
$root=Join-Path $temp $name
$folder=Join-Path $root $id.ToString('N')
if(Test-Path -LiteralPath $root){throw 'Test folder already exists'}
$lease=$null
$session=$null
try {
    [void][IO.Directory]::CreateDirectory($folder)
    $lease=[IO.File]::Open((Join-Path $root 'bounds.pending'),[IO.FileMode]::CreateNew,
        [IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $argsForTest=@{
        SessionId=$id;SessionRoot=$root;ProcessId=5;StartedUtcTicks=[DateTime]::FromFileTimeUtc(123).Ticks
        MainHandle=1;TableHandle=2;DocumentNumber='1';SupplierName='S';RowCount=500
        DeadlineUtcTicks=[DateTime]::UtcNow.AddSeconds(60).Ticks
    }
    $session=New-GingerBaselineTabSession @argsForTest
    if($session -isnot [GingerMenuAccess+BaselineTabSession] -or
       $session.Reader -isnot [GingerMenuAccess+BaselineReader]){throw 'Wrong reader or unexpected output'}
    $entries=@([IO.Directory]::GetFileSystemEntries($folder))
    if($entries.Count -ne 1 -or $entries[0] -ine (Join-Path $folder 'reader.lock')){
        throw 'Unexpected files before reading'
    }
    $session.Dispose()
    $session=$null
    if([guid]::new([IO.File]::ReadAllBytes($entries[0])) -ne $id){throw 'Wrong session identity'}
    Write-Output "PASS: bound session factory and lease, no capture or OCR ($([IntPtr]::Size*8)-bit)"
}finally{
    if($null -ne $session){$session.Dispose()}
    if($null -ne $lease){$lease.Dispose()}
    $full=[IO.Path]::GetFullPath($root)
    if([IO.Path]::GetDirectoryName($full) -ine $temp -or [IO.Path]::GetFileName($full) -cne $name){
        throw 'Unexpected test root'
    }
    Remove-Item -LiteralPath $full -Recurse -Force
}
