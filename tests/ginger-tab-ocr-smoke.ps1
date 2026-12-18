# Windows PowerShell 5.1. Only decode generated pixels. Never recognize real text.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'ginger-tab-ocr-contract-smoke.ps1')
. (Join-Path $PSScriptRoot 'ginger-tab-ocr-fixture.ps1')
Add-Type -AssemblyName System.Drawing
$checks=0
$none=[Threading.CancellationToken]::None
function Assert-Ocr([bool]$ok,[string]$reason){
    $script:checks++
    if(!$ok){throw $reason}
}
function New-TestPng([int]$width,[int]$height) {
    $bmp=[Drawing.Bitmap]::new($width,$height)
    $stream=[IO.MemoryStream]::new()
    try {
        $brush=[Drawing.Graphics]::FromImage($bmp)
        try {
            $brush.Clear([Drawing.Color]::White)
            $brush.FillRectangle([Drawing.Brushes]::Black,12,12,40,9)
        }finally{$brush.Dispose()}
        $bmp.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }finally{$stream.Dispose();$bmp.Dispose()}
}
function Denied-Ocr([Threading.Tasks.Task]$task,[switch]$Canceled) {
    $failed=$false
    try { $null=$task.Wait(5000) } catch {
        if($_.Exception.ToString().Contains('synthetic-sensitive-text')){throw 'Provider exception disclosed'}
        $failed=$true
    }
    Assert-Ocr ($failed -and $task.IsCompleted -and $task.IsCanceled -eq $Canceled.IsPresent) 'Incorrect OCR failure or wait expired'
    if(!$Canceled){
        Assert-Ocr ($task.IsFaulted -and $task.Exception.GetBaseException().Message -ceq 'Local tab OCR unavailable') 'Unsanitized failure'
    }
}
function Invalid-Png([byte[]]$bytes) {
    $engine=[SyntheticTabOcr]::new()
    Denied-Ocr $engine.ReadPng.Invoke($bytes,$none)
    Assert-Ocr ($engine.Limits -eq 0 -and $engine.Calls -eq 0) 'Invalid image reached the backend'
}
$png=New-TestPng 151 27
$engine=[SyntheticTabOcr]::new()
$engine.Caption='  Test  '
$copy=$png.Clone()
$ok=$engine.ReadPng.Invoke($copy,$none)
[Array]::Clear($copy,0,$copy.Length)
Assert-Ocr ($ok.Wait(5000) -and $ok.Result -ceq 'Test') 'Fresh owned PNG did not decode'
Assert-Ocr ($engine.Width -eq 226 -and $engine.Height -eq 40 -and $engine.Calls -eq 1 -and $engine.Released()) 'Unexpected 1.5x scale or leaked bitmap'
$engine=[SyntheticTabOcr]::new()
$engine.Maximum=226
Denied-Ocr $engine.ReadPng.Invoke($png,$none)
Assert-Ocr ($engine.Limits -eq 1 -and !$engine.Calls) 'Rounded-up size limit missed'
$engine=[SyntheticTabOcr]::new()
$engine.Maximum=227
$ok=$engine.ReadPng.Invoke($png,$none)
Assert-Ocr ($ok.Wait(5000) -and $ok.Result -ceq 'Synthetic') 'Valid size at limit rejected'
foreach($size in @(@(24,28),@(150,24),@(150,145),@(12313,25))){
    Invalid-Png (New-TestPng $size[0] $size[1])
}
Invalid-Png $null
Invalid-Png ([byte[]]::new(44))
Invalid-Png ([byte[]]::new(8388609))
foreach($offset in @(0,7,8,12,19,23,24,25,26,27,28,30,33,37,41,($png.Length-15),($png.Length-1))){
    $bad=$png.Clone();$bad[$offset]=$bad[$offset] -bxor 1
    Invalid-Png $bad
}
Invalid-Png ([byte[]]($png+$png))
Invalid-Png ([byte[]]$png[0..($png.Length-2)])
# Duplicate a genuine metadata chunk, preserving its original CRC.
$metaSize=12+[int]$png[36]
Invalid-Png ([byte[]]($png[0..32]+$png[33..(32+$metaSize)]+$png[33..($png.Length-1)]))
foreach($mode in 'limit-error','null-task','null-lines','duplicate','no-lines','fault','throw','cancel'){
    $engine=[SyntheticTabOcr]::new()
    $engine.Mode=$mode
    Denied-Ocr $engine.ReadPng.Invoke($png,$none)
    Assert-Ocr ($engine.Calls -eq [int]($mode -ne 'limit-error') -and $engine.Released()) "Unexpected engine calls or leaked input for $mode"
}
foreach($badText in @('',('x'*257),'   ',('a'+[char]10+'b'),('a'+[char]0+'b'),('a'+[char]0x2028+'b'))){
    $engine=[SyntheticTabOcr]::new()
    $engine.Caption=$badText
    Denied-Ocr $engine.ReadPng.Invoke($png,$none)
    Assert-Ocr ($engine.Calls -eq 1 -and $engine.Released()) 'Invalid label caused a retry'
}
foreach($timeout in 0,15001){
    $engine=[SyntheticTabOcr]::new();$engine.Milliseconds=$timeout
    Denied-Ocr $engine.ReadPng.Invoke($png,$none)
    Assert-Ocr (!$engine.Limits -and !$engine.Calls) 'Invalid timeout entered decoder'
}
$cts=[Threading.CancellationTokenSource]::new()
try{
    $cts.Cancel()
    $engine=[SyntheticTabOcr]::new()
    Denied-Ocr $engine.ReadPng.Invoke($png,$cts.Token) -Canceled
    Assert-Ocr (!$engine.Limits -and !$engine.Calls) 'Pre-cancelled request started'
}finally{$cts.Dispose()}
foreach($mode in 'pending','sync','timeout'){
    $cts=[Threading.CancellationTokenSource]::new()
    $engine=[SyntheticTabOcr]::new()
    $engine.Mode=$mode
    if($mode -eq 'timeout'){$engine.Mode='pending';$engine.Milliseconds=900}
    try {
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $task=$engine.ReadPng.Invoke($png,$cts.Token)
        Assert-Ocr ($clock.ElapsedMilliseconds -lt 2000 -and $engine.Started.Wait(4000)) 'Task was not returned before synchronous provider completion'
        if($mode -ne 'timeout'){$cts.Cancel()}
        Denied-Ocr $task -Canceled
        Assert-Ocr ($engine.Canceled -and $engine.Alive -and $engine.Calls -eq 1) 'Pending bitmap released or cancellation lost'
    }finally{
        $engine.Release.Set()
        $engine.Finish()
        $cts.Dispose()
    }
    Assert-Ocr ($engine.Released() -and $task.IsCanceled -and $engine.Calls -eq 1) 'Late result accepted, retry issued or input leaked'
}
foreach($mode in 'native-error','native-canceled','native-result-error'){
    $engine=[SyntheticTabOcr]::new()
    $engine.Mode=$mode
    Denied-Ocr $engine.ReadPng.Invoke($png,$none)
    Assert-Ocr ($engine.Calls -eq 1 -and $engine.Released()) 'Failed native request retried or retained a bitmap'
    Assert-Ocr ($engine.Operation.ResultsRead -eq [int]($mode -eq 'native-result-error')) 'Unexpected native result access'
}
$engine=[SyntheticTabOcr]::new()
$engine.Mode='native'
$cts=[Threading.CancellationTokenSource]::new()
try {
    $task=$engine.ReadPng.Invoke($png,$cts.Token)
    Assert-Ocr ($engine.Started.Wait(4000)) 'Native fixture never reached recognition'
    $cts.Cancel()
    Denied-Ocr $task -Canceled
    Assert-Ocr ($engine.Operation.CancelRequested.Wait(3000) -and $engine.Alive) 'Native cancellation closed pending input'
    $engine.Operation.Complete()
    Assert-Ocr ($engine.Released() -and $task.IsCanceled) 'Terminal native callback did not release its input'
}finally{$cts.Dispose()}
# Run last. A failed native binding ends the lifetime of the one-shot adapter.
$engine=[SyntheticTabOcr]::new()
$engine.Mode='unbound'
Denied-Ocr $engine.ReadPng.Invoke($png,$none)
Assert-Ocr ($engine.Operation.CancelRequested.Wait(3000) -and $engine.Alive) 'Lost pending operation during failed registration'
Denied-Ocr $engine.ReadPng.Invoke($png,$none)
Assert-Ocr ($engine.Calls -eq 1 -and $engine.Limits -eq 1) 'Unbound operation did not block later reads'
# Compile the unchanged production helpers separately. Never call ReadPng on them.
$unexpected=@(& (Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-ocr.ps1'))
Assert-Ocr ($unexpected.Count -eq 0) 'Adapter emitted output at import'
Write-Output "PASS: $checks in-memory decoder, OCR substitution, lifetime and cancellation checks on $([IntPtr]::Size*8)-bit"
