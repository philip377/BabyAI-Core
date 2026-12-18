# Windows PowerShell 5.1, standalone process. A synthetic wire format only.
# No session directory, device access, OCR, document or price list is needed.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$noise=@(. (Join-Path $PSScriptRoot '../scripts/windows/ginger-baseline-input.ps1'))
if($noise.Count){throw 'Input adapter emitted output during import'}
$parse=[GingerBaselineInput].GetMethod('Parse',[Reflection.BindingFlags]'Static,NonPublic')
if(!$parse){throw 'Missing internal frame parser'}
$checks=0
$utf8=[Text.UTF8Encoding]::new($false,$true)
$unicode=([char]0x42F).ToString()+[char]0x451+[char]::ConvertFromUtf32(0x1F338)
$defaults=@{
    SessionId=[guid]'11223344-5566-7788-99aa-bbccddeeff00'; ProcessId=[uint32]5
    StartedUtcTicks=[DateTime]::UtcNow.AddMinutes(-1).Ticks; MainHandle=[long]42; TableHandle=[long]43
    RowCount=500; DeadlineUtcTicks=[DateTime]::UtcNow.AddSeconds(60).Ticks
    SessionRoot='X:\synthetic-path-secret\'+$unicode
    DocumentNumber='synthetic-doc-secret-'+$unicode; SupplierName='synthetic-name-secret-'+$unicode
}
function Assert-Frame([bool]$ok,[string]$reason){
    $script:checks++
    if(!$ok){throw $reason}
}
# Build frames independently from the application. By default even malformed
# fields have a correct digest so semantic checks cannot pass on checksum alone.
function New-TestFrame([hashtable]$Changes=@{}){
    $values=$defaults.Clone()
    foreach($key in $Changes.Keys){$values[$key]=$Changes[$key]}
    $out=[IO.MemoryStream]::new()
    $writer=[IO.BinaryWriter]::new($out,$utf8,$true)
    $hash=[Security.Cryptography.SHA256]::Create()
    try {
        $version=if($Changes.ContainsKey('Version')){$Changes.Version}else{'UNIXGB01'}
        $writer.Write([Text.Encoding]::ASCII.GetBytes($version))
        $writer.Write($values.SessionId.ToByteArray())
        $writer.Write([int]$values.ProcessId)
        $writer.Write([long]$values.StartedUtcTicks)
        $writer.Write([long]$values.MainHandle)
        $writer.Write([long]$values.TableHandle)
        $writer.Write([int]$values.RowCount)
        $writer.Write([long]$values.DeadlineUtcTicks)
        if($out.Length -ne 64){throw 'Invalid fixture header'}
        foreach($key in 'SessionRoot','DocumentNumber','SupplierName'){
            $data=$values[$key]
            if($data -isnot [byte[]]){$data=$utf8.GetBytes([string]$data)}
            $size=if($Changes.ContainsKey($key+'Length')){$Changes[$key+'Length']}else{$data.Length}
            $writer.Write([uint16]$size)
            $writer.Write([byte[]]$data)
        }
        if($Changes.ContainsKey('Tail')){$writer.Write([byte[]]$Changes.Tail)}
        $writer.Write($hash.ComputeHash($out.ToArray()))
        return ,$out.ToArray()
    }finally{$writer.Dispose();$out.Dispose();$hash.Dispose()}
}
function Read-TestFrame([byte[]]$Bytes){
    $parameters=[object[]]::new(1)
    $parameters[0]=$Bytes
    return $parse.Invoke($null,$parameters)
}
function Assert-Denied([scriptblock]$Operation,[string]$Case){
    $errorRecord=$null
    try {$null=& $Operation}catch{$errorRecord=$_}
    Assert-Frame ($null -ne $errorRecord) "Unexpectedly accepted a frame: $Case"
    $cause=$errorRecord.Exception.GetBaseException()
    Assert-Frame ($cause -is [IO.InvalidDataException] -and $cause.Message -ceq 'Invalid Ginger baseline input' -and
        !$cause.InnerException -and $errorRecord.Exception.ToString() -notmatch 'synthetic-(path|doc|name)-secret') "Unsanitized failure: $Case"
}
function Deny-Frame([byte[]]$Bytes,[string]$Case){
    Assert-Denied {Read-TestFrame $Bytes} $Case
}
function Deny-Field([string]$Field,$Value){
    $change=@{};$change[$Field]=$Value
    Deny-Frame (New-TestFrame $change) $Field
}

$valid=New-TestFrame
$parsed=Read-TestFrame $valid
foreach($name in $defaults.Keys){
    Assert-Frame ([object]::Equals($parsed.$name,$defaults[$name])) "Changed field or type: $name"
}
$largeRoot='d:\'+(('a'*204+'\')*4)+('x'*201)
$wide=Read-TestFrame (New-TestFrame @{SessionRoot=$largeRoot;DocumentNumber='0'*512;SupplierName=$unicode*128;RowCount=1})
Assert-Frame ($wide.SessionRoot.Length -eq 1024 -and $wide.DocumentNumber.Length -eq 512 -and
    $wide.SupplierName.Length -eq 512 -and $wide.RowCount -eq 1) 'Valid character limit rejected'
$lower=Read-TestFrame (New-TestFrame @{SessionRoot='y:\folder';MainHandle=[int]::MaxValue;ProcessId=[int]::MaxValue})
Assert-Frame ($lower.SessionRoot -ceq 'y:\folder' -and $lower.MainHandle -eq [int]::MaxValue -and
    $lower.ProcessId -eq [int]::MaxValue) 'Valid local root or positive integer limit changed'

Deny-Frame $null 'null'
Deny-Frame ([byte[]]::new(0)) 'empty'
for($i=1;$i -lt $valid.Length;$i++){
    Deny-Frame ([byte[]]$valid[0..($i-1)]) 'truncated'
}
foreach($index in 0,8,24,28,36,44,52,56,64,66,($valid.Length-33),($valid.Length-1)){
    $corrupt=$valid.Clone()
    $corrupt[$index]=$corrupt[$index] -bxor 1
    Deny-Frame $corrupt 'modified payload or digest'
}
Deny-Frame ([byte[]]($valid+0)) 'trailing byte'
Deny-Frame ([byte[]]($valid+$valid)) 'concatenated frames'
Deny-Frame ([byte[]]::new(8295)) 'over limit'
Deny-Field 'Tail' ([byte[]](17,18))
Deny-Field 'Version' 'UNIXGB02'
Deny-Field 'SessionId' ([guid]::Empty)
foreach($key in 'ProcessId','StartedUtcTicks','MainHandle','TableHandle','RowCount','DeadlineUtcTicks'){
    foreach($v in 0,-1){Deny-Field $key $v}
}
Deny-Field 'RowCount' 501
Deny-Field 'MainHandle' $defaults.TableHandle
Deny-Field 'StartedUtcTicks' ([DateTime]::UtcNow.AddSeconds(5).Ticks)
Deny-Field 'StartedUtcTicks' ([long]::MaxValue)
Deny-Field 'DeadlineUtcTicks' ([DateTime]::UtcNow.AddSeconds(-1).Ticks)
Deny-Field 'DeadlineUtcTicks' ([long]::MaxValue)
foreach($key in 'MainHandle','TableHandle'){
    $high=[long][int]::MaxValue+1
    if([IntPtr]::Size -eq 4){Deny-Field $key $high}
    else{
        $change=@{};$change[$key]=$high
        Assert-Frame ((Read-TestFrame (New-TestFrame $change)).$key -eq $high) '64-bit handle narrowed'
    }
}
foreach($key in 'SessionRoot','DocumentNumber','SupplierName'){
    foreach($text in '',' ',('(null)'),([char]0x2003).ToString()){Deny-Field $key $text}
    foreach($c in 0,9,10,13,31,127,0x85,0x2028,0x2029,0xFEFF){
        Deny-Field $key ($defaults[$key]+[char]$c+'x')
    }
    Deny-Field $key (([char]0xFEFF).ToString()+$defaults[$key])
    foreach($badBytes in @([byte[]](0xFF),[byte[]](0xC0,0xAF),[byte[]](0xED,0xA0,0x80),[byte[]](0xE2,0x82))){
        Deny-Field $key ([byte[]]($utf8.GetBytes($defaults[$key])+$badBytes))
    }
    foreach($size in 0,1,65535){Deny-Field ($key+'Length') $size}
    $limit=if($key -eq 'SessionRoot'){4096}else{2048}
    Deny-Field $key ([byte[]]::new($limit+1))
}
Deny-Field 'SessionRoot' ($largeRoot+'a')
foreach($key in 'DocumentNumber','SupplierName'){Deny-Field $key ('a'*513)}
foreach($path in 'X:\','X:relative','relative','\folder','\\host\share','\\?\X:\folder','\\.\device',
        '1:\folder','X:/folder','X:\folder\','X:\folder\\sub','X:\.\folder','X:\folder\..\sub','X:\file:alternate',
        'X:\trailing.\child','X:\trailing \child','X:\trailing.','X:\trailing ','X:\f*','X:\f?','X:\f|','X:\f<',
        'X:\f>','X:\f"','X:\NUL','X:\com1.bin\sub','X:\folder\AUX.txt'){
    Deny-Field 'SessionRoot' $path
}
# The public reader is single-use even after premature EOF. No second buffer
# may be consumed and no reset hook is used by this test.
$short=[IO.MemoryStream]::new($valid,0,($valid.Length-1),$false)
$retry=[IO.MemoryStream]::new($valid,$false)
try{
    Assert-Denied {[GingerBaselineInput]::Read($short)} 'incomplete stream'
    Assert-Frame ($short.Position -eq $short.Length) 'Premature EOF test did not reach the last byte'
    Assert-Denied {[GingerBaselineInput]::Read($retry)} 'retry after error'
    Assert-Frame ($retry.Position -eq 0) 'A second frame was consumed after an error'
}finally{$short.Dispose();$retry.Dispose()}
Write-Output "PASS: $checks synthetic request, UTF-8, bound, checksum and single-use checks ($([IntPtr]::Size*8)-bit)"
