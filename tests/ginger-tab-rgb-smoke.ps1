# Synthetic, in-memory bitmaps only. No desktop provider or OCR engine.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(-not ('GingerTabImage' -as [type])){
    . (Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-imaging.ps1')
}
$script:rgbChecks=0
function Test-RgbRegion([Drawing.Rectangle]$Desktop,[Drawing.Rectangle]$Area,[Drawing.Bitmap]$Bitmap,
                        [int]$Reads,[byte[]]$Expected,[switch]$ThrowOnRead) {
    $script:rgbChecks++
    $trace=@{count=0;area=$null}
    $provider=[Func[Drawing.Rectangle,Drawing.Bitmap]]{
        param($request)
        $trace.count++
        $trace.area=$request
        if($ThrowOnRead){throw 'Synthetic provider failure'}
        return $Bitmap
    }
    try {
        $failed=$false
        try {
            $rgb=[GingerTabImage]::ReadRgb24($Area.X,$Area.Y,$Area.Width,$Area.Height,$Desktop,$provider)
        } catch {
            if($null -ne $Expected){throw}
            $failed=$true
        }
        if($trace.count -ne $Reads -or ($Reads -and !$trace.area.Equals($Area))){
            throw "Unexpected region or repeated provider call in case $script:rgbChecks"
        }
        if($null -eq $Expected){
            if(!$failed){throw "Invalid region or provider accepted in case $script:rgbChecks"}
        } elseif($rgb -isnot [byte[]] -or $rgb.Length -ne $Expected.Length -or
                 [Convert]::ToBase64String($rgb) -cne [Convert]::ToBase64String($Expected)){
            throw "RGB channels, stride or row order changed in case $script:rgbChecks"
        }
        if($Reads -and $null -ne $Bitmap){
            $disposed=$false
            try {$null=$Bitmap.GetPixel(0,0)} catch {$disposed=$true}
            if(!$disposed){throw 'Provider bitmap leaked'}
        }
    } finally {if($null -ne $Bitmap){$Bitmap.Dispose()}}
}

$desktop=[Drawing.Rectangle]::new(-500,-100,800,400)
$area=[Drawing.Rectangle]::new(-500,-100,151,17)
$expected=[byte[]]::new(151*17*3)
$expected[0]=89;$expected[1]=12;$expected[2]=7
$expected[453]=4;$expected[454]=198;$expected[455]=250
$expected[-3]=63;$expected[-2]=99;$expected[-1]=53
foreach($format in 'Format24bppRgb','Format32bppRgb','Format32bppArgb'){
    $frame=[Drawing.Bitmap]::new(151,17,[Drawing.Imaging.PixelFormat]$format)
    $g=[Drawing.Graphics]::FromImage($frame)
    try {$g.Clear([Drawing.Color]::Black)} finally {$g.Dispose()}
    $frame.SetPixel(0,0,[Drawing.Color]::FromArgb(89,12,7))
    $frame.SetPixel(0,1,[Drawing.Color]::FromArgb(4,198,250))
    $frame.SetPixel(150,16,[Drawing.Color]::FromArgb(63,99,53))
    Test-RgbRegion $desktop $area $frame 1 $expected
}
# Nonuniform pixels across every row, with all four stride alignments.
foreach($width in 150,151,152,153){
    $region=[Drawing.Rectangle]::new(0,0,$width,16)
    $pattern=[byte[]]::new(3*$width*16)
    $frame=[Drawing.Bitmap]::new($width,16,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
    for($y=0;$y -lt 16;$y++){
        for($x=0;$x -lt $width;$x++){
            $offset=3*($y*$width+$x)
            $pattern[$offset]=($x+7*$y) % 256
            $pattern[$offset+1]=(17*$x+$y) % 256
            $pattern[$offset+2]=(255-$x+11*$y) % 256
            $frame.SetPixel($x,$y,[Drawing.Color]::FromArgb($pattern[$offset],$pattern[$offset+1],$pattern[$offset+2]))
        }
    }
    Test-RgbRegion $desktop $region $frame 1 $pattern
}
# The physical first row is the visual last row. Leave guard rows above the
# high address so a wrong stride sign fails the comparison without overrunning.
$stride=456
$top=16*$stride
$bytes=[byte[]]::new(34*$stride)
$bytes[$top]=7;$bytes[$top+1]=12;$bytes[$top+2]=89
$bytes[$top-$stride]=250;$bytes[$top-$stride+1]=198;$bytes[$top-$stride+2]=4
$bytes[450]=53;$bytes[451]=99;$bytes[452]=63
for($i=453;$i -lt $bytes.Length;$i+=$stride){$bytes[$i]=255}
$memory=[Runtime.InteropServices.Marshal]::AllocHGlobal($bytes.Length)
try {
    [Runtime.InteropServices.Marshal]::Copy($bytes,0,$memory,$bytes.Length)
    $frame=[Drawing.Bitmap]::new(151,17,-$stride,[Drawing.Imaging.PixelFormat]::Format24bppRgb,[IntPtr]::Add($memory,$top))
    Test-RgbRegion $desktop $area $frame 1 $expected
} finally {[Runtime.InteropServices.Marshal]::FreeHGlobal($memory)}

foreach($bad in @(
    [Drawing.Rectangle]::new(-501,-100,151,17),[Drawing.Rectangle]::new(-500,-101,151,17),
    [Drawing.Rectangle]::new(150,0,151,17),[Drawing.Rectangle]::new(0,284,151,17),
    [Drawing.Rectangle]::new(0,0,149,16),[Drawing.Rectangle]::new(0,0,150,15),
    [Drawing.Rectangle]::new(0,0,150,41),[Drawing.Rectangle]::new(0,0,-1,17),
    [Drawing.Rectangle]::new([int]::MaxValue,0,150,16),[Drawing.Rectangle]::new(0,[int]::MaxValue,150,16)
)){Test-RgbRegion $desktop $bad $null 0}
Test-RgbRegion ([Drawing.Rectangle]::new(0,0,5000,100)) ([Drawing.Rectangle]::new(0,0,4097,40)) $null 0
Test-RgbRegion ([Drawing.Rectangle]::new(0,0,0,0)) $area $null 0
Test-RgbRegion $desktop $area $null 1
Test-RgbRegion $desktop $area $null 1 -ThrowOnRead
Test-RgbRegion $desktop $area ([Drawing.Bitmap]::new(150,17,[Drawing.Imaging.PixelFormat]::Format24bppRgb)) 1
Test-RgbRegion $desktop $area ([Drawing.Bitmap]::new(151,18,[Drawing.Imaging.PixelFormat]::Format24bppRgb)) 1
Test-RgbRegion $desktop $area ([Drawing.Bitmap]::new(151,17,[Drawing.Imaging.PixelFormat]::Format8bppIndexed)) 1
$alpha=[Drawing.Bitmap]::new(151,17,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g=[Drawing.Graphics]::FromImage($alpha)
try {$g.Clear([Drawing.Color]::Blue)} finally {$g.Dispose()}
$alpha.SetPixel(150,16,[Drawing.Color]::FromArgb(254,0,0,255))
Test-RgbRegion $desktop $area $alpha 1
$small=[Drawing.Rectangle]::new(150,284,150,16)
Test-RgbRegion $desktop $small ([Drawing.Bitmap]::new(150,16,[Drawing.Imaging.PixelFormat]::Format24bppRgb)) 1 ([byte[]]::new(150*16*3))
$large=[Drawing.Rectangle]::new(-2048,0,4096,40)
Test-RgbRegion $large $large ([Drawing.Bitmap]::new(4096,40,[Drawing.Imaging.PixelFormat]::Format24bppRgb)) 1 ([byte[]]::new(4096*40*3))

function Test-InvalidLabel([byte[]]$Pixels,[int]$Width,[int]$Height,[bool]$Selected,[int]$Limit) {
    $script:rgbChecks++
    try {$unexpected=[GingerTabImage]::PrepareLabel($Pixels,$Width,$Height,$Selected,$Limit)} catch {return}
    if($null -ne $unexpected){$unexpected.Dispose()}
    throw "Invalid OCR input accepted in case $script:rgbChecks"
}
foreach($selected in @($true,$false)){
    $pixels=[byte[]]::new(150*24*3)
    for($i=0;$i -lt $pixels.Length;$i+=3){
        if($selected){$pixels[$i+1]=75;$pixels[$i+2]=175}
        else {$pixels[$i]=230;$pixels[$i+1]=230;$pixels[$i+2]=230}
    }
    Test-InvalidLabel $pixels 150 24 $selected 4096
    $ink=if($selected){255}else{0}
    for($y=8;$y -lt 16;$y++){
        for($x=45;$x -lt 85;$x++){
            $i=3*(150*$y+$x)
            $pixels[$i]=$ink;$pixels[$i+1]=$ink;$pixels[$i+2]=$ink
        }
    }
    $original=$pixels.Clone()
    $label=[GingerTabImage]::PrepareLabel($pixels,150,24,$selected,4096)
    try {
        $script:rgbChecks++
        if($label.Width -lt 140 -or $label.Width -gt 148 -or $label.Height -lt 44 -or $label.Height -gt 52 -or
           $label.GetPixel(11,11).ToArgb() -ne [Drawing.Color]::White.ToArgb() -or
           $label.GetPixel($label.Width-12,$label.Height-12).ToArgb() -ne [Drawing.Color]::White.ToArgb() -or
           $label.GetPixel(72,24).R -gt 50){throw 'Invalid scale, contrast, padding or trim'}
        if([Convert]::ToBase64String($pixels) -cne [Convert]::ToBase64String($original)){throw 'Reference pixels mutated'}
    } finally {$label.Dispose()}
    Test-InvalidLabel $pixels 150 24 $selected 180
    Test-InvalidLabel $pixels 150 24 $selected 0
    Test-InvalidLabel $pixels 150 25 $selected 4096
    Test-InvalidLabel $pixels 150 23 $selected 4096
}
Test-InvalidLabel $null 150 24 $true 4096
Test-InvalidLabel ([byte[]]::new(4)) ([int]::MaxValue) 40 $false 4096
Write-Output "PASS: $script:rgbChecks synthetic RGB24 provider, geometry and label checks"
