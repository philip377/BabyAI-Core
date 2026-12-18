# Synthetic bitmaps and Tasks. No real window, OCR engine or input.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(-not ('GingerTabImageSource' -as [type])){
    . (Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-imaging.ps1')
}
$checks=0
function Require-Failure([scriptblock]$Action) {
    $script:checks++
    try { $null=& $Action }
    catch {
        if($_.Exception.ToString().Contains('synthetic-sensitive-text')){throw 'Provider detail leaked'}
        return
    }
    throw "Unexpected imaging result at check $script:checks"
}
function New-TestSource([string]$Mode,[int]$Budget=10000,[int]$Limit=4096,[int]$Lifetime=30000) {
    $script:state=@{mode=$Mode;bounds=0;regions=0;calls=0;token=$null;task=$null}
    $bounds=[Func[Drawing.Rectangle]]{
        $state.bounds++
        if($state.mode -eq 'bounds' -and $state.bounds -gt 1){return [Drawing.Rectangle]::new(1,0,500,500)}
        return [Drawing.Rectangle]::new(0,0,500,500)
    }
    $region=[Func[Drawing.Rectangle,Drawing.Bitmap]]{
        param($area)
        $state.regions++
        if($state.mode -eq 'read-error'){throw 'synthetic-sensitive-text'}
        $image=[Drawing.Bitmap]::new($area.Width,$area.Height,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $graphics=[Drawing.Graphics]::FromImage($image)
        try {
            $graphics.Clear([Drawing.Color]::White)
            $graphics.FillRectangle([Drawing.Brushes]::Black,15,6,40,9)
        }finally{$graphics.Dispose()}
        return $image
    }
    $recognize={
        param($png,$token)
        $state.calls++
        $state.token=$token
        if($png.Length -lt 8 -or $png[0] -ne 137 -or $png[1] -ne 80){throw 'PNG signature missing'}
        $state.task=[Threading.Tasks.TaskCompletionSource[string]]::new()
        switch($state.mode){
            'no-task' {return $null}
            'throw' {throw 'synthetic-sensitive-text'}
            'fault' {$state.task.SetException([InvalidOperationException]::new('synthetic-sensitive-text'))}
            'cancelled' {$state.task.SetCanceled()}
            'pending' {}
            'blank' {$state.task.SetResult('  ')}
            'long' {$state.task.SetResult(('x'*257))}
            'multiline' {$state.task.SetResult("Test"+[Environment]::NewLine+"Test")}
            'nul' {$state.task.SetResult("Test"+[char]0+"Test")}
            default {$state.task.SetResult('valid')}
        }
        return $state.task.Task
    }
    return [GingerTabImageSource]::new($bounds,$region,$recognize,$Limit,
        [DateTime]::UtcNow.AddMilliseconds($Lifetime).Ticks,$Budget)
}
foreach($mode in @('bounds','read-error')){
    $source=New-TestSource $mode
    Require-Failure {$source.ReadPixels.Invoke(0,0,150,24)}
    Require-Failure {$source.ReadPixels.Invoke(0,0,150,24)}
    if($state.regions -ne 1 -or $state.calls){throw 'Repeated a failed region request'}
}
$source=New-TestSource 'ok'
$rgb=$source.ReadPixels.Invoke(0,0,150,24)
for($i=0;$i -lt 3;$i++){
    $result=$source.ReadLabel.Invoke($rgb,150,24,$false)
    if($result.Length -ne 1 -or $result[0] -cne 'valid'){throw 'Unexpected OCR result'}
}
Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
if($state.calls -ne 3){throw 'Unexpected fourth OCR invocation'}
foreach($mode in @('no-task','throw','fault','cancelled','blank','long','multiline','nul')){
    $source=New-TestSource $mode
    Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
    Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
    if($state.calls -ne 1){throw "Wrong failure boundary for $mode"}
}
Require-Failure {New-TestSource 'ok' 0}
Require-Failure {New-TestSource 'ok' 15001}
Require-Failure {New-TestSource 'ok' 1000 4096 -100}
$source=New-TestSource 'ok' 5000 75
Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
if($state.calls){throw 'Oversized label entered OCR'}
$source=New-TestSource 'pending' 500
$clock=[Diagnostics.Stopwatch]::StartNew()
Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
if($clock.ElapsedMilliseconds -gt 5000 -or !$state.token.IsCancellationRequested -or $state.calls -ne 1){
    throw 'Lost bounded cancellation'
}
$state.task.SetResult('late')
Require-Failure {$source.ReadPixels.Invoke(0,0,150,24)}
if($state.regions){throw 'Accepted late completion'}
$source=New-TestSource 'ok' 500
$null=$source.ReadLabel.Invoke($rgb,150,24,$false)
[Threading.Thread]::Sleep(550)
Require-Failure {$source.ReadLabel.Invoke($rgb,150,24,$false)}
if($state.calls -ne 1){throw 'Second label restarted the shared OCR budget'}
$source=New-TestSource 'ok' 1000 4096 50
[Threading.Thread]::Sleep(75)
Require-Failure {$source.ReadPixels.Invoke(0,0,150,24)}
if($state.bounds -or $state.regions){throw 'Expired session accessed provider'}
Write-Output "PASS: $checks imaging failures, budget, cancellation and no-retry checks"
