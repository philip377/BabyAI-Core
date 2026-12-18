# Called by ginger-baseline-packet-smoke.ps1. Only the in-memory Fixture is available.
param([Parameter(Mandatory)][guid]$SessionId,[string]$TestRoot,[switch]$RevokeTab,[long]$DeadlineUtcTicks,[IO.Stream]$BridgeSource)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-imaging.ps1')
. (Join-Path $PSScriptRoot 'ginger-tab-ocr-fixture.ps1')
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
$invalidGroup=@('table-handle','root-handle','self-parent','overlap','gap','width','height','outside')

function Test-TabSession([string]$Fault,[switch]$UseImages,[switch]$BeforeCopy,[switch]$UseBridge,[string]$Handoff,
                         [string]$LateStage) {
    $temporary=!$UseBridge -and ($Handoff -or ($Fault -and !$RevokeTab) -or !$TestRoot)
    $id=if($temporary){[guid]::NewGuid()}else{$SessionId}
    $name='unix-tab-test-'+$id.ToString('N')
    $root=if($temporary){Join-Path $temp $name}else{$TestRoot}
    if(!$UseBridge){$folder=Join-Path $root $id.ToString('N')}
    if($temporary){[void][IO.Directory]::CreateDirectory($folder)}
    $session=$null;$reservation=$null
    try {
        if($temporary){
            $reservation=[IO.File]::Open((Join-Path $root 'bounds.pending'),[IO.FileMode]::CreateNew,
                [IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        }
        [Fixture]::SetUpWideTable()
        [Fixture]::SetPacketRow()
        $state=@{images=0;ocr=0;injected=$false;encoded=0;switched=$false;atFault=0}
        $injectLate={
            if(!$temporary -or $state.injected -or [Fixture]::valuesRead -ne 3000){throw 'Wrong late fault boundary'}
            switch($Fault){
                'other-active' {$state.switched=$true}
                'focus' {[Fixture]::FocusLost=$true}
                'stop' {[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
                default {throw 'Unknown late fault'}
            }
            $state.injected=$true
            $state.atFault=$state.images
        }
        $sample=[Func[Drawing.Bitmap,byte[]]]{
            param($image)
            $state.images++
            $index=[Fixture]::LastTabIndex
            if($index -notin @(0,1,2) -or $image.Width -ne 150 -or $image.Height -ne 16 -or
                [Fixture]::DcReleases -ne $state.images){
                throw 'Unexpected frame or live DC during conversion'
            }
            if($Fault -eq 'changed-after-ocr' -and $state.images -eq 4){
                $state.injected=$true
                $different=$frames[$index].Clone(); $different[3]=9
                return ,$different
            }
            if($Fault -eq 'two-blue' -and $index -eq 0){$state.injected=$true;return ,$other}
            if($Fault -eq 'inactive' -and $index -eq 1){$state.injected=$true;return ,$inactive}
            if($Fault -eq 'short'){ $state.injected=$true;return ,([byte[]]::new(17)) }
            # First frame after reading the last cell, or the very last frame after encoding.
            if(!$state.injected -and [Fixture]::valuesRead -eq 3000 -and
               (($LateStage -eq 'second' -and !$state.encoded -and $index -eq 0) -or
                ($LateStage -eq 'release' -and $state.encoded -eq 1 -and $index -eq 2))){
                & $injectLate
            }
            if($state.switched){
                if($Handoff -ne 'changed-last'){return ,(New-TabPixels $index ($index -ne 1))}
                if($index -eq 2){
                    $different=$frames[$index].Clone(); $different[-1]=1
                    return ,$different
                }
            }
            if(!$LateStage -and [Fixture]::valuesRead -ge 1500 -and !$state.injected -and $Fault){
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
        if(!$temporary -and $DeadlineUtcTicks){$deadline=[Math]::Min($deadline,$DeadlineUtcTicks)}
        if($UseImages){
            # Only the geometric shape of the synthetic ink identifies a label.
            # Only the Windows in-memory PNG decoder runs. OCR is a C# fake.
            [Fixture]::DrawTab=[Action[Drawing.Bitmap,int]]{
                param($image,$index)
                $state.images++
                if(!$BeforeCopy -and $state.images -eq 1 -and $Fault -and $Fault -ne 'other-active'){
                    $state.injected=$true
                    switch($Fault){
                        'focus' {[Fixture]::FocusLost=$true}
                        'stop' {[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
                        default {[Fixture]::TabFault=$Fault}
                    }
                }
                $selected=$index -eq 1
                if($Fault -eq 'other-active' -and [Fixture]::valuesRead -ge 1500){
                    $state.injected=$true
                    $selected=$index -eq 0
                }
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
            }
            $engine=[SyntheticTabOcr]::new()
            $engine.Caption=$caption
            $engine.Mode='shape'
            if($UseBridge){
                if($null -eq $BridgeSource -or $TestRoot -or $Fault -notin @('','other-active')){throw 'Wrong bridge setup'}
                & (Join-Path $PSScriptRoot 'ginger-baseline-reader-fixture.ps1') -Source $BridgeSource -Recognizer $engine -Switched:$RevokeTab
                return
            }
            $images=[GingerTabImageSource]::new($engine.ReadPng,4096,$deadline,15000)
            $sample=$images.ReadBoundPixels
            $ocr=$images.ReadLabel
        }
        $session=[Fixture+BaselineTabSession]::new($id,$root,5,$started,1,2,'1','S',500,$deadline,$sample,$ocr)
        $locked=$false
        try {
            $second=[IO.File]::OpenRead((Join-Path $folder 'reader.lock'))
            $second.Dispose()
        }catch [IO.IOException]{$locked=$true}
        if(!$locked){throw 'Lease was not exclusive'}
        if($Handoff){
            # Each changed field must fail before reading any pixels or cells.
            if(!$temporary -or $Fault){throw 'Handoff test requires its own reservation'}
            $binding=@($id,$root,5,$started,1,2,'1','S',500,$deadline)
            $otherBinding=@([guid]::NewGuid(),($root+'x'),6,($started+1),11,22,'2','T',499,($deadline+1))
            for($i=0;$i -lt $binding.Length;$i++){
                $b=$binding.Clone()
                $b[$i]=$otherBinding[$i]
                $denied=$false
                try {$session.VerifyRequest($b[0],$b[1],$b[2],$b[3],$b[4],$b[5],$b[6],$b[7],$b[8],$b[9])}
                catch {$denied=$true}
                if(!$denied){throw "Accepted changed request field $i"}
            }
            $session.VerifyRequest($id,$root,5,$started,1,2,'1','S',500,$deadline)
            if([Fixture]::valuesRead -or [Fixture]::DcRequests){throw 'Read during identity guard'}
        }
        if($BeforeCopy){
            $state.injected=$true
            switch($Fault){
                'focus' {[Fixture]::FocusLost=$true}
                'stop' {[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
                default {[Fixture]::TabFault=$Fault}
            }
        }
        $result=[Collections.Generic.List[string]]::new()
        $failed=$false
        try {
            if($LateStage){
                # The real reader invokes this test encoder between baseline_encode and baseline_release.
                $encode=[Func[object,string]]{
                    param($payload)
                    $state.encoded++
                    if($LateStage -eq 'encode'){& $injectLate}
                    return '{"synthetic":true}'
                }
                $session.Reader.ReadPacket($encode) | ForEach-Object {$result.Add($_)}
            }else{
                Read-GingerBaselinePacket $session | ForEach-Object {$result.Add($_)}
            }
        }catch {
            if(!$Fault){throw}
            if($LateStage -and $_.Exception.GetBaseException().Message -notin
                @('Ginger baseline tab or session changed','Synthetic foreground lost')){throw}
            $failed=$true
        }
        if($UseImages){
            $state.ocr=$engine.Calls
            if($engine.Alive -or $engine.Limits -ne $engine.Calls){throw 'Incomplete synthetic OCR operation'}
        }
        if($LateStage){
            $expectedImages=$state.atFault+[int]($LateStage -eq 'encode' -and $Fault -eq 'other-active')
            if(!$failed -or !$state.injected -or $result.Count -or $state.encoded -ne [int]($LateStage -ne 'second') -or
               $state.images -ne $expectedImages -or $state.ocr -ne 3 -or [Fixture]::Fetches -ne 2 -or
               [Fixture]::valuesRead -ne 3000 -or $reservation.Length){
                throw "Late fault returned a packet or performed extra work: $LateStage/$Fault"
            }
            # An encoded value is not an issued response. Neither handoff nor a fresh read can reuse it.
            foreach($retry in 'handoff','read'){
                try {
                    if($retry -eq 'handoff'){
                        $session.VerifyResponse('{"synthetic":true}',$id,$root,5,$started,1,2,'1','S',500,$deadline)
                    }else{$null=$session.Reader.ReadPacket($encode)}
                    throw "Late fault accepted a second $retry"
                }catch {if($_.Exception.GetBaseException().Message -cne 'Ginger baseline session stopped'){throw}}
            }
            if([Fixture]::valuesRead -ne 3000 -or $state.images -ne $expectedImages){throw 'Repeated late read'}
        }
        if($Handoff){
            if($result.Count -ne 1 -or [Fixture]::valuesRead -ne 3000){throw 'Missing handoff input'}
            $reply=$result[0]
            $supplier='S'
            switch($Handoff){
                'different-reply' {$reply=$reply.Replace('"sessionId"','"otherId"')}
                'different-owner' {$supplier='T'}
                'changed-tab' {$state.switched=$true}
                'changed-last' {$state.switched=$true}
                'changed-document' {[Fixture]::TabFault='document'}
                'stopped' {[IO.File]::WriteAllText((Join-Path $root 'STOP'),'test')}
                'lost-reservation' {$reservation.Dispose()}
                'lost-focus' {[Fixture]::FocusLost=$true}
                'ok' {}
                default {throw 'Unknown handoff test'}
            }
            $expectedCopies=$state.images
            if($Handoff -in @('ok','changed-last')){$expectedCopies+=3}
            if($Handoff -eq 'changed-tab'){$expectedCopies++}
            $success=$false
            try {$session.VerifyResponse($reply,$id,$root,5,$started,1,2,'1',$supplier,500,$deadline);$success=$true}
            catch {
                if($Handoff -eq 'ok' -or ($Handoff -in @('changed-tab','changed-last','changed-document') -and
                    $_.Exception.GetBaseException().Message -cne 'Ginger baseline tab or session changed')){throw}
            }
            if($success -ne ($Handoff -eq 'ok')){throw "Unsafe response: $Handoff"}
            [Fixture]::FocusLost=$false
            [Fixture]::TabFault=''
            $state.switched=$false
            $again=$false
            try {$session.VerifyResponse($result[0],$id,$root,5,$started,1,2,'1','S',500,$deadline);$again=$true}
            catch {}
            if($again -or $state.images -ne $expectedCopies -or [Fixture]::BitCopies -ne $expectedCopies -or
               [Fixture]::valuesRead -ne 3000 -or [Fixture]::Selects -or $state.ocr -ne 3 -or
               [Fixture]::DcReleases -ne [Fixture]::DcGranted -or ($Handoff -ne 'lost-reservation' -and $reservation.Length)){
                throw 'Repeated response, read or resource leak'
            }
            return
        }
        $session.Dispose()
        $again=$null
        try {$again=[Fixture+BaselineTabSession]::new($id,$root,5,$started,1,2,'1','S',500,$deadline,$sample,$ocr)}
        catch {}
        if($null -ne $again){$again.Dispose();throw 'Reopened a used tab session'}
        if([Fixture]::Selects -ne 0 -or [Fixture]::Fetches -gt 2 -or $state.ocr -gt 3){
            throw 'Unexpected input, repeat read or repeated OCR'
        }
        if([Fixture]::DcReleases -ne [Fixture]::DcGranted){
            throw "A synthetic DC was leaked or released twice: $Fault"
        }
        if($BeforeCopy){
            $requests=if($Fault -in @('focus','stop') -or $Fault -in $invalidGroup){0}else{1}
            $granted=if($Fault -eq 'no-dc'){0}else{$requests}
            $copies=if($Fault -in @('copy-failed','copy-threw')){1}else{0}
            if([Fixture]::DcRequests -ne $requests -or [Fixture]::DcGranted -ne $granted -or
               [Fixture]::BitCopies -ne $copies -or $state.images -ne 0){
                throw "Unexpected DC request, copy or retry before drawing: $Fault"
            }
        }elseif([Fixture]::DcRequests -ne $state.images -or [Fixture]::DcGranted -ne $state.images -or
                 [Fixture]::BitCopies -ne $state.images){
            throw "Copies and synthetic frames do not agree: $Fault"
        }
        if($Fault){
            if(!$state.injected -or !$failed -or $result.Count -or (Test-Path -LiteralPath (Join-Path $root 'bounds.local.json'))){
                throw "Tab guard failed: $Fault"
            }
            if(!$LateStage -and $Fault -ne 'document' -and [Fixture]::valuesRead -gt 1500){throw "Read after $Fault"}
            if(!$LateStage -and $Fault -eq 'other-active' -and [Fixture]::valuesRead -ne 1500){throw 'Wrong switch point'}
            if($UseImages -and $Fault -ne 'other-active' -and
               ((!$BeforeCopy -and $state.images -ne 1) -or $state.ocr -ne 0 -or [Fixture]::valuesRead -ne 0)){
                throw "Used pixels after the context changed: $Fault"
            }
            return
        }
        if($result.Count -ne 1 -or $state.ocr -ne 3 -or $state.images -lt 3*70 -or
           [Fixture]::valuesRead -ne 3000 -or [Fixture]::Fetches -ne 2){throw 'Incomplete independent tab verification'}
        return $result[0]
    }finally{
        [Fixture]::DrawTab=$null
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
    if(!$TestRoot -and $null -eq $BridgeSource){throw 'Expected a disposable .NET test session'}
    Test-TabSession 'other-active' -UseImages -UseBridge:($null -ne $BridgeSource)
    return
}
foreach($stage in 'second','encode','release'){
    foreach($fault in 'other-active','focus','stop'){Test-TabSession $fault -LateStage $stage}
}
foreach($handoff in @('ok','different-reply','different-owner','stopped','lost-reservation','lost-focus',
                     'changed-tab','changed-last','changed-document')){
    Test-TabSession '' -Handoff $handoff
}
foreach($fault in @('changed-after-ocr','two-blue','inactive','short','duplicate-label','suffix','no-label',
    'extra-output','ocr-stop','other-active','pixels','stop','lost-lock','focus','budget','capture-failed',
    'moved','parent','duplicate','missing','extra','covered','foreign','scale','document','resize','unreadable','lost-reservation')){
    Test-TabSession $fault
}
Test-TabSession 'other-active' -UseImages
$guards=@('stop','focus','foreign-parent','hidden-parent','detached-parent','parent-clip','root-clip','lost-z-order','z-cycle',
          'tab-overlay','parent-overlay','root-overlay','child-overlay','wrong-dc','wrong-origin',
          'missing-origin','short-clip','offset-clip','complex-clip')
foreach($fault in ($guards+$invalidGroup+@('no-dc','copy-failed','copy-threw'))){Test-TabSession $fault -UseImages -BeforeCopy}
foreach($fault in ($guards+@('foreign','moved','resize','covered','release-failed'))){Test-TabSession $fault -UseImages}
Test-TabSession '' -UseImages -UseBridge:($null -ne $BridgeSource)
