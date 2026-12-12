# Experimental local visual navigation. No product matching or catalogue writes.
[CmdletBinding()]
param(
    [switch]$ConfirmNavigation,
    [Parameter(Mandatory=$true)][ValidateRange(1,4294967295)][uint32]$ExpectedProcessId,
    [Parameter(Mandatory=$true)][ValidateRange(1,[long]::MaxValue)][long]$ExpectedWindowHandle,
    [Parameter(Mandatory=$true)][ValidateNotNullOrEmpty()][string]$ExpectedDocumentNumber,
    [Parameter(Mandatory=$true)][ValidateNotNullOrEmpty()][string]$ExpectedSupplier,
    [Parameter(Mandatory=$true)][ValidateNotNullOrEmpty()][string]$OutputDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if (-not $ConfirmNavigation) { throw 'Navigation and local screen observation confirmation required' }
if([string]::IsNullOrWhiteSpace($ExpectedDocumentNumber) -or $ExpectedDocumentNumber.Length -gt 512 -or
   [string]::IsNullOrWhiteSpace($ExpectedSupplier) -or $ExpectedSupplier.Length -gt 512) {
    throw 'Expected document identity required'
}
$outputRoot=[IO.Path]::GetPathRoot($OutputDirectory)
$driveRoot=$outputRoot -match '^[A-Za-z]:[\\/]$'
$uncRoot=$outputRoot -match '^\\\\[^\\/:?]+\\[^\\/:?]+\\?$' -and -not $outputRoot.StartsWith('\\.\')
if(-not $driveRoot -and -not $uncRoot){throw 'Absolute output directory required'}
$directory=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $directory){throw 'Output exists; tab input retry prohibited'}
$ocrScript=Join-Path $PSScriptRoot 'ginger-windows-ocr.ps1'
if(-not (Test-Path -LiteralPath $ocrScript -PathType Leaf)){throw 'Local Windows OCR script unavailable'}
# Bind to the caller's observed process before importing or activating the driver.
$targets=@(Get-Process -Id $ExpectedProcessId -ErrorAction Stop)
if($targets.Count -ne 1 -or [IO.Path]::GetFileName($targets[0].Path) -ine 'Ginger4.exe' -or
   $targets[0].MainWindowHandle.ToInt64() -ne $ExpectedWindowHandle) {
    throw 'Caller Ginger process or window changed; no navigation'
}
$window=[IntPtr]$ExpectedWindowHandle
$processId=$ExpectedProcessId
$expectedDocument=[pscustomobject]@{Number=$ExpectedDocumentNumber;Supplier=$ExpectedSupplier}
[void][IO.Directory]::CreateDirectory($directory)
# The exclusive receipt also prevents two callers from using the same new directory.
$intentPath=Join-Path $directory 'navigation-intent.json'
$intent=[IO.File]::Open($intentPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
try {
    $json=[pscustomobject]@{operation='SelectNewMatchingTab';process_id=$processId;window_handle=$ExpectedWindowHandle;
        document=$expectedDocument;can_match=$false;time_utc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json -Depth 4
    $bytes=[Text.Encoding]::UTF8.GetBytes($json)
    $intent.Write($bytes,0,$bytes.Length)
    $intent.Flush($true)
} finally {$intent.Dispose()}
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-navigation.ps1'))
& ([scriptblock]::Create($source.Substring(0,$source.IndexOf('$processes = @('))))
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @([Drawing.Bitmap].Assembly.Location) -TypeDefinition @'
using System.Drawing;
public static class GingerTabContrast {
    // Trim empty tab background for OCR only; click geometry remains native.
    public static Bitmap TrimInk(Bitmap source) {
        int left=source.Width, top=source.Height, right=-1, bottom=-1;
        for(int y=6;y<source.Height-6;y++) for(int x=6;x<source.Width-6;x++) {
            Color c=source.GetPixel(x,y);
            if(c.R<100 && c.G<100 && c.B<100) {
                left=System.Math.Min(left,x); right=System.Math.Max(right,x);
                top=System.Math.Min(top,y); bottom=System.Math.Max(bottom,y);
            }
        }
        if(right<left || bottom<top) throw new System.InvalidOperationException("No tab text pixels");
        Bitmap result=new Bitmap(right-left+25,bottom-top+25);
        using(Graphics g=Graphics.FromImage(result)) {
            g.Clear(Color.White);
            g.DrawImage(source,new Rectangle(12,12,right-left+1,bottom-top+1),
                new Rectangle(left,top,right-left+1,bottom-top+1),GraphicsUnit.Pixel);
        }
        return result;
    }
    public static Bitmap LightText(Bitmap source) {
        Bitmap result=new Bitmap(source.Width,source.Height);
        for(int y=0;y<source.Height;y++) for(int x=0;x<source.Width;x++) {
            Color c=source.GetPixel(x,y);
            result.SetPixel(x,y,c.R>150 && c.G>150 && c.B>150 ? Color.Black : Color.White);
        }
        return result;
    }
}
'@
[GingerMenuAccess]::WaitForReadableWindow($window,$processId)
$initialDocument=[GingerMenuAccess]::ReadDocumentIdentity($window,$processId)
if($initialDocument.Number -cne $expectedDocument.Number -or $initialDocument.Supplier -cne $expectedDocument.Supplier) {
    throw 'Caller supplier price document changed; no navigation'
}
[GingerMenuAccess]::ActivateForRead($window,$processId)
function Read-TabFrame($Tab,[string]$Name) {
    [GingerMenuAccess]::RequireTabTarget($window,$processId,$Tab)
    $bmp=[Drawing.Bitmap]::new($Tab.Width,$Tab.Height)
    $graphics=[Drawing.Graphics]::FromImage($bmp)
    $scaled=[Drawing.Bitmap]::new($Tab.Width*3,$Tab.Height*3)
    $drawing=[Drawing.Graphics]::FromImage($scaled)
    $memory=[IO.MemoryStream]::new()
    try {
        $graphics.CopyFromScreen($Tab.X,$Tab.Y,0,0,$bmp.Size)
        [GingerMenuAccess]::RequireTabTarget($window,$processId,$Tab)
        $drawing.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $drawing.DrawImage($bmp,0,0,$scaled.Width,$scaled.Height)
        $scaled.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
        $bytes=$memory.ToArray()
        $path=Join-Path $directory ($Name+'.png')
        [IO.File]::WriteAllBytes($path,$bytes)
        $hash=[Security.Cryptography.SHA256]::Create()
        try {$digest=[Convert]::ToBase64String($hash.ComputeHash($bytes))} finally {$hash.Dispose()}
        $blue=0; $samples=0
        for($y=2;$y -lt $bmp.Height-2;$y+=2) {
            for($x=4;$x -lt $bmp.Width-4;$x+=5) {
                $p=$bmp.GetPixel($x,$y); $samples++
                if($p.B -gt $p.R+30 -and $p.B -gt $p.G+15) {$blue++}
            }
        }
        $ratio=$blue/[double][Math]::Max(1,$samples)
        $ocrSource=$scaled
        $contrast=$null
        if($ratio -ge 0.5) {
            $contrast=[GingerTabContrast]::LightText($scaled)
            $ocrSource=$contrast
        }
        try {
            $trimmed=[GingerTabContrast]::TrimInk($ocrSource)
            try {$ocrPath=Join-Path $directory ($Name+'-ocr.png'); $trimmed.Save($ocrPath,[Drawing.Imaging.ImageFormat]::Png)} finally {$trimmed.Dispose()}
        } finally {if($null -ne $contrast){$contrast.Dispose()}}
        [pscustomobject]@{path=$path;ocr_path=$ocrPath;hash=$digest;blue_ratio=$ratio}
    } finally {$memory.Dispose();$drawing.Dispose();$scaled.Dispose();$graphics.Dispose();$bmp.Dispose()}
}
function Invoke-TabOcr([string]$Path) {
    $json=& $ocrScript -ImagePath $Path
    return (ConvertFrom-Json -InputObject ($json -join [Environment]::NewLine))
}
# Begin bound tab selection orchestration.
function Require-PriceDocument {
    # Identity alone permits only the exact, visually verified tab transition.
    # A full product-table proof is mandatory after that transition below.
    $document=[GingerMenuAccess]::ReadDocumentIdentity($window,$processId)
    if($document.Number -cne $expectedDocument.Number -or $document.Supplier -cne $expectedDocument.Supplier){throw 'Supplier price document changed'}
}
function Require-TabGeometry($Expected) {
    $fresh=@([GingerMenuAccess]::TabCandidates($window,$processId))
    if($Expected.Count -ne 3 -or $fresh.Count -ne 3){throw 'Tab group changed; no retry'}
    foreach($tab in $Expected) {
        $same=@($fresh | Where-Object {
            $_.Handle -eq $tab.Handle -and $_.Parent -eq $tab.Parent -and
            $_.X -eq $tab.X -and $_.Y -eq $tab.Y -and $_.Width -eq $tab.Width -and $_.Height -eq $tab.Height
        })
        if($same.Count -ne 1){throw 'Tab geometry changed; no retry'}
    }
}
Require-PriceDocument
$candidates=@([GingerMenuAccess]::TabCandidates($window,$processId))
if($candidates.Count -ne 3){throw 'One three-tab group required'}
$readings=@()
for($i=0;$i -lt $candidates.Count;$i++) {
    try {
        $frame=Read-TabFrame $candidates[$i] ('before-'+$i)
    } catch {
        if ($_.Exception.GetBaseException() -isnot [GingerUiBusyException]) { throw }
        # A transient timeout during observation precedes any navigation input.
        Start-Sleep -Milliseconds 400
        Require-PriceDocument
        Require-TabGeometry $candidates
        $frame=Read-TabFrame $candidates[$i] ('before-'+$i)
    }
    $lines=Invoke-TabOcr $frame.ocr_path
    $texts=@(foreach($line in $lines){if($null -ne $line){$line.text}})
    $label=([GingerMenuAccess]::Normalize(($texts -join ' ')) -replace '\s+',' ').Replace('—','-').Replace('–','-')
    $readings+= [pscustomobject]@{tab=$candidates[$i];frame=$frame;label=$label;index=$i}
}
$readings | Select-Object index,label,@{n='blue_ratio';e={$_.frame.blue_ratio}} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $directory 'labels.json') -Encoding UTF8
$selected=@($readings | Where-Object label -eq 'сопоставление - новые')
if($selected.Count -ne 1){throw 'Exact new matching tab label not uniquely recognized; no click'}
Require-PriceDocument
Require-TabGeometry $candidates
foreach($reading in $readings) {
    $fresh=Read-TabFrame $reading.tab ('recheck-'+$reading.index)
    if($fresh.hash -ne $reading.frame.hash){throw 'Tab pixels changed after OCR; no click'}
}
$target=$selected[0]
$alreadySelected=$target.frame.blue_ratio -ge 0.5
# OCR and frame reads can be slow. Bind again after them, for both click and no-op.
Require-PriceDocument
Require-TabGeometry $candidates
[GingerMenuAccess]::RequireTabTarget($window,$processId,$target.tab)
if(-not $alreadySelected){[GingerMenuAccess]::ClickVerifiedTab($window,$processId,$target.tab,$true)}
Start-Sleep -Milliseconds 500
Require-TabGeometry $candidates
$after=Read-TabFrame $target.tab 'after'
$othersBlue=@($readings | Where-Object { $_.index -ne $target.index } | ForEach-Object { (Read-TabFrame $_.tab ('after-'+$_.index)).blue_ratio } | Where-Object {$_ -ge 0.5})
if($after.blue_ratio -lt 0.5 -or $othersBlue.Count -ne 0){throw 'Selected-tab appearance not verified; no retry'}
[GingerMenuAccess]::RequireWindow($window,$processId)
Require-PriceDocument
Require-TabGeometry $candidates
$confirmedDocument=[GingerMenuAccess]::ReadPriceDocument($window,$processId)
if($confirmedDocument.Number -cne $expectedDocument.Number -or $confirmedDocument.Supplier -cne $expectedDocument.Supplier) {
    throw 'Supplier price document changed after tab selection; no retry'
}
[pscustomobject]@{status='new_matching_tab_visually_selected';clicked=(-not $alreadySelected);can_match=$false;
    process_id=$processId;window_handle=$window.ToInt64();document=$expectedDocument;
    document_number_and_supplier_stable=$true;diagnostics=$directory} | ConvertTo-Json -Depth 4
# End bound tab selection orchestration.
