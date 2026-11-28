param(
    [Parameter(Mandatory=$true)][string]$ImagePath,
    [ValidateRange(1,30)][int]$TimeoutSeconds=15
)
$ErrorActionPreference='Stop'
$ocrClock=[Diagnostics.Stopwatch]::StartNew()
$ocrTimeoutMilliseconds=$TimeoutSeconds*1000
$ocrState=@{MayHavePendingOperation=$false}
# Pure Task waiting is kept separate so timeout/fault semantics can be tested
# without loading WinRT or observing a real image/window.
function Get-OcrRemainingMilliseconds([Diagnostics.Stopwatch]$Clock,[int]$TimeoutMilliseconds,[string]$Stage) {
    if($null -eq $Clock -or -not $Clock.IsRunning -or $TimeoutMilliseconds -le 0){throw 'Invalid local OCR deadline'}
    $remaining=[long]$TimeoutMilliseconds-$Clock.ElapsedMilliseconds
    if($remaining -le 0){throw [TimeoutException]::new("Local Windows OCR timed out during $Stage; shared budget ${TimeoutMilliseconds}ms exhausted; no retry")}
    return [int]$remaining
}
function Wait-OcrTask([Threading.Tasks.Task]$Task,[Diagnostics.Stopwatch]$Clock,[int]$TimeoutMilliseconds,[string]$Stage) {
    if($null -eq $Task){throw 'Local Windows OCR task unavailable'}
    $remaining=Get-OcrRemainingMilliseconds $Clock $TimeoutMilliseconds $Stage
    $completed=$false
    try {$completed=$Task.Wait($remaining)} catch {
        # Wait wraps fault/cancellation in AggregateException. Preserve the
        # original failure through GetResult, but never await an unfinished task.
        if($Task.IsCompleted){return $Task.GetAwaiter().GetResult()}
        throw
    }
    if(-not $completed){throw [TimeoutException]::new("Local Windows OCR timed out during $Stage; shared budget ${TimeoutMilliseconds}ms exhausted; no retry")}
    return $Task.GetAwaiter().GetResult()
}
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null=[Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
$null=[Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
$null=[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
function Await([scriptblock]$StartOperation,[Type]$ResultType,[string]$Stage) {
    # Check before creating a new native operation, not just before waiting.
    $null=Get-OcrRemainingMilliseconds $ocrClock $ocrTimeoutMilliseconds $Stage
    $operation=& $StartOperation
    $ocrState.MayHavePendingOperation=$true
    $task=$null
    $method=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Count -eq 1 -and $_.GetGenericArguments().Count -eq 1 } | Select-Object -First 1
    try {
        $task=$method.MakeGenericMethod($ResultType).Invoke($null,@($operation))
        return Wait-OcrTask $task $ocrClock $ocrTimeoutMilliseconds $Stage
    } catch {
        # Cancel is only a request. Do not Close a running IAsyncInfo, or dispose
        # inputs still used by it. Failure unwinds the caller; its process has an
        # outer deadline. No retry/background PowerShell callback is started.
        if($null -eq $task -or -not $task.IsCompleted){try {$operation.Cancel()} catch {}}
        throw
    } finally {
        if($null -ne $task -and $task.IsCompleted){$ocrState.MayHavePendingOperation=$false}
    }
}
$file=Await { [Windows.Storage.StorageFile]::GetFileFromPathAsync($ImagePath) } ([Windows.Storage.StorageFile]) 'read-image'
$stream=Await { $file.OpenAsync([Windows.Storage.FileAccessMode]::Read) } ([Windows.Storage.Streams.IRandomAccessStream]) 'open-stream'
try {
    $decoder=Await { [Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream) } ([Windows.Graphics.Imaging.BitmapDecoder]) 'decode-image'
    $transform=[Windows.Graphics.Imaging.BitmapTransform]::new()
    $transform.ScaledWidth=[uint32]($decoder.PixelWidth*1.5)
    $transform.ScaledHeight=[uint32]($decoder.PixelHeight*1.5)
    $bitmap=Await { $decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,[Windows.Graphics.Imaging.BitmapAlphaMode]::Ignore,$transform,[Windows.Graphics.Imaging.ExifOrientationMode]::IgnoreExifOrientation,[Windows.Graphics.Imaging.ColorManagementMode]::DoNotColorManage) } ([Windows.Graphics.Imaging.SoftwareBitmap]) 'decode-bitmap'
    try {
        $engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
        if($null -eq $engine){throw 'Local Windows OCR language unavailable'}
        $result=Await { $engine.RecognizeAsync($bitmap) } ([Windows.Media.Ocr.OcrResult]) 'recognize-text'
        $items=@(foreach($line in $result.Lines) {
            [pscustomobject]@{text=$line.Text;words=@($line.Words | ForEach-Object { @{text=$_.Text;x=$_.BoundingRect.X/1.5;y=$_.BoundingRect.Y/1.5;width=$_.BoundingRect.Width/1.5;height=$_.BoundingRect.Height/1.5} })}
        })
        ConvertTo-Json -InputObject $items -Depth 5
    } finally {if(-not $ocrState.MayHavePendingOperation){$bitmap.Dispose()}}
} finally {if(-not $ocrState.MayHavePendingOperation){$stream.Dispose()}}
