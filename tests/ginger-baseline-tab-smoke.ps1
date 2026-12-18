# Called by ginger-baseline-packet-smoke.ps1. Only the in-memory Fixture is available.
param([Parameter(Mandatory)][guid]$SessionId,[string]$TestRoot,[switch]$RevokeTab)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-imaging.ps1')
$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
if($TestRoot){
    $TestRoot=[IO.Path]::GetFullPath($TestRoot)
    if([IO.Path]::GetDirectoryName($TestRoot) -ine $temp -or
       [IO.Path]::GetFileName($TestRoot) -notlike 'unix-baseline-test-*' -or
       !(Test-Path -LiteralPath (Join-Path $TestRoot 'bounds.pending') -PathType Leaf)){
        throw 'Expected a disposable .NET test session'
    }
}
# RGB24 buffers, including a non-blue border tag so the fake OCR can identify each label.
function New-TabPixels([int]$index,[bool]$selected) {
    $rgb=[byte[]]::new(150*16*3)
    $rgb[0]=$index
    if($selected){for($i=2;$i -lt $rgb.Length;$i+=3){$rgb[$i]=160}}
    return ,$rgb
}
$frames=@((New-TabPixels 0 $false),(New-TabPixels 1 $true),(New-TabPixels 2 $false))
$other=New-TabPixels 0 $true
$inactive=New-TabPixels 1 $false
$caption=-join ([char[]]@(1057,1086,1087,1086,1089,1090,1072,1074,1083,1077,1085,1080,1077,32,8212,32,1085,1086,1074,1099,1077))
$started=[DateTime]::FromFileTimeUtc(123).Ticks

function Test-TabSession([string]$Fault,[switch]$UseImages) {
    $temporary=($Fault -and !$RevokeTab) -or !$TestRoot
    $id=if($temporary){[guid]::NewGuid()}else{$SessionId}
    $name='unix-tab-test-'+$id.ToString('N')
    $root=if($temporary){Join-Path $temp $name}else{$TestRoot}
    $folder=Join-Path $root $id.ToString('N')
    if($temporary){[void][IO.Directory]::CreateDirectory($folder)}
    $session=$null;$reservation=$null
    try {
        if($temporary){
            $reservation=[IO.File]::Open((Join-Path $root 'bounds.pending'),[IO.FileMode]::CreateNew,
                [IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        }
        [Fixture]::SetUpWideTable()
        [Fixture]::SetPacketRow()
        $state=@{images=0;ocr=0;injected=$false}
        $sample=[Func[int,int,int,int,byte[]]]{
            param($left,$top,$width,$height)
            $state.images++
            $index=[int](($left-10)/152)
            if($left -ne 10+152*$index -or $top -ne 20 -or $width -ne 150 -or $height -ne 16){
                throw 'Unexpected region'
            }
            if($Fault -eq 'changed-after-ocr' -and $state.images -eq 4){
                $state.injected=$true
                $different=$frames[$index].Clone(); $different[3]=9
                return ,$different
            }
            if($Fault -eq 'two-blue' -and $index -eq 0){$state.injected=$true;return ,$other}
            if($Fault -eq 'inactive' -and $index -eq 1){$state.injected=$true;return ,$inactive}
            if($Fault -eq 'short'){ $state.injected=$true;return ,([byte[]]::new(17)) }
            if([Fixture]::valuesRead -ge 1500 -and !$state.injected -and $Fault){
                $state.injected=$true
                switch($Fault){
                    'other-active' {return ,$other}
                    'pixels' {$changed=$frames[$index].Clone();$changed[50]=99;return ,$changed}
                    'stop' {[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
                    'lost-lock' {$session.Dispose()}
                    'lost-reservation' {$reservation.Dispose()}
                    'focus' {[Fixture]::FocusLost=$true}
                    'budget' {[Fixture]::BudgetExhausted=$true}
                    'capture-failed' {throw 'No test frame'}
                    default {[Fixture]::TabFault=$Fault}
                }
            }
            return ,$frames[$index]
        }
        $ocr={
            param($pixels,$width,$height,$selected)
            $state.ocr++
            if(!$Fault -and $selected -ne ($pixels[0] -eq 1)){throw 'Invalid contrast selection'}
            if($width -ne 150 -or $height -ne 16 -or $state.ocr -gt 3){throw 'Unexpected OCR request'}
            if($Fault -eq 'duplicate-label'){$state.injected=$true;return $caption}
            if($Fault -eq 'suffix'){$state.injected=$true;return ($caption+' extra')}
            if($Fault -eq 'no-label'){$state.injected=$true;return $null}
            if($Fault -eq 'extra-output'){$state.injected=$true;return @('text',$caption)}
            if($Fault -eq 'ocr-stop'){$state.injected=$true;[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
            if($pixels[0] -eq 1){return ("  "+$caption+"  ")}
            return 'Other'
        }
        $deadline=[DateTime]::UtcNow.AddSeconds(60).Ticks
        if($UseImages){
            # Only the geometric shape of the synthetic ink identifies a label.
            # This exercises the RGB24 and PNG paths without desktop or WinRT.
            $bounds=[Func[Drawing.Rectangle]]{return [Drawing.Rectangle]::new(-200,-50,900,400)}
            $region=[Func[Drawing.Rectangle,Drawing.Bitmap]]{
                param($area)
                $state.images++
                if($area.Y -ne 20 -or $area.Width -ne 150 -or $area.Height -ne 16 -or
                   $area.X -notin @(10,162,314)){throw 'Invalid requested tab area'}
                if($state.images -eq 1 -and $Fault -in @('foreign','moved','resize','covered','focus')){
                    $state.injected=$true
                    if($Fault -eq 'focus'){[Fixture]::FocusLost=$true}else{[Fixture]::TabFault=$Fault}
                }
                $selected=$area.X -eq 162
                if($Fault -eq 'other-active' -and [Fixture]::valuesRead -ge 1500){
                    $state.injected=$true
                    $selected=$area.X -eq 10
                }
                $image=[Drawing.Bitmap]::new(150,16,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
                $g=[Drawing.Graphics]::FromImage($image)
                try {
                    if($selected){
                        $g.Clear([Drawing.Color]::FromArgb(0,70,165))
                        $g.FillRectangle([Drawing.Brushes]::White,30,5,50,6)
                    }else{
                        $g.Clear([Drawing.Color]::LightGray)
                        $g.FillRectangle([Drawing.Brushes]::Black,30,5,20,6)
                    }
                }finally{$g.Dispose()}
                return $image
            }
            $local={
                param($png,$token)
                $state.ocr++
                $token.ThrowIfCancellationRequested()
                $stream=[IO.MemoryStream]::new($png,$false)
                try{
                    $label=[Drawing.Bitmap]::new($stream)
                    try{
                        if($label.GetPixel(13,13).R -gt 100){throw 'Ink lost'}
                        $text=if($label.Width -gt 130){$caption}else{'Other'}
                    }finally{$label.Dispose()}
                }finally{$stream.Dispose()}
                $t=[Threading.Tasks.TaskCompletionSource[string]]::new()
                $t.SetResult($text)
                return $t.Task
            }
            $images=[GingerTabImageSource]::new($bounds,$region,$local,4096,$deadline,15000)
            $sample=$images.ReadPixels
            $ocr=$images.ReadLabel
        }
        $session=[Fixture+BaselineTabSession]::new($id,$root,5,$started,1,2,'1','S',500,$deadline,$sample,$ocr)
        $locked=$false
        try {
            $second=[IO.File]::OpenRead((Join-Path $folder 'reader.lock'))
            $second.Dispose()
        }catch [IO.IOException]{$locked=$true}
        if(!$locked){throw 'Lease was not exclusive'}
        $result=[Collections.Generic.List[string]]::new()
        $failed=$false
        try {Read-GingerBaselinePacket $session | ForEach-Object {$result.Add($_)}}
        catch {if(!$Fault){throw};$failed=$true}
        $session.Dispose()
        $again=$null
        try {$again=[Fixture+BaselineTabSession]::new($id,$root,5,$started,1,2,'1','S',500,$deadline,$sample,$ocr)}
        catch {}
        if($null -ne $again){$again.Dispose();throw 'Reopened a used tab session'}
        if([Fixture]::Selects -ne 0 -or [Fixture]::Fetches -gt 2 -or $state.ocr -gt 3){
            throw 'Unexpected input, repeat read or repeated OCR'
        }
        if($Fault){
            if(!$state.injected -or !$failed -or $result.Count -or (Test-Path -LiteralPath (Join-Path $root 'bounds.local.json'))){
                throw "Tab guard failed: $Fault"
            }
            if($Fault -ne 'document' -and [Fixture]::valuesRead -gt 1500){throw "Read after $Fault"}
            if($Fault -eq 'other-active' -and [Fixture]::valuesRead -ne 1500){throw 'Wrong switch point'}
            if($UseImages -and $Fault -ne 'other-active' -and
               ($state.images -ne 1 -or $state.ocr -ne 0 -or [Fixture]::valuesRead -ne 0)){
                throw 'Used pixels after the context changed'
            }
            return
        }
        if($result.Count -ne 1 -or $state.ocr -ne 3 -or $state.images -lt 3*70 -or
           [Fixture]::valuesRead -ne 3000 -or [Fixture]::Fetches -ne 2){throw 'Incomplete independent tab verification'}
        return $result[0]
    }finally{
        if($null -ne $session){$session.Dispose()}
        if($null -ne $reservation){$reservation.Dispose()}
        if($temporary){
            $full=[IO.Path]::GetFullPath($root)
            if([IO.Path]::GetDirectoryName($full) -ine $temp -or [IO.Path]::GetFileName($full) -cne $name){
                throw 'Unexpected temporary root'
            }
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
}

if($RevokeTab){
    if(!$TestRoot){throw 'Expected a disposable .NET test session'}
    Test-TabSession 'other-active' -UseImages
    return
}
foreach($fault in @('changed-after-ocr','two-blue','inactive','short','duplicate-label','suffix','no-label',
    'extra-output','ocr-stop','other-active','pixels','stop','lost-lock','focus','budget','capture-failed',
    'moved','parent','duplicate','missing','extra','covered','foreign','scale','document','resize','unreadable','lost-reservation')){
    Test-TabSession $fault
}
Test-TabSession 'other-active' -UseImages
foreach($fault in @('foreign','moved','resize','covered','focus')){Test-TabSession $fault -UseImages}
Test-TabSession '' -UseImages
