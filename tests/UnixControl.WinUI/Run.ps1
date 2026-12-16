# Standalone Windows smoke. The installed application, tray, bridge worker,
# notification registration and real task directory are never started or used.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$source = Join-Path $root 'desktop/BabyAI.Desktop'
$temporary = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$testName = 'unix-control-' + [Guid]::NewGuid().ToString('N')
$sandbox = Join-Path $temporary $testName
$dir = Join-Path $sandbox 'desktop/BabyAI.Desktop'
$helpers = Join-Path $sandbox 'scripts/windows'
try {
    $null = New-Item -ItemType Directory -Path $dir, $helpers -Force
    Copy-Item -Path (Join-Path $source '*') -Include *.cs,*.xaml,*.csproj,*.targets,*.manifest -Destination $dir
    Copy-Item -LiteralPath (Join-Path $source 'Assets') -Recurse -Destination $dir
    Copy-Item -Path (Join-Path $root 'scripts/windows/*') -Include ginger-*.ps1,ginger-desktop-plan.py,test-ginger-cpu-ocr.ps1 -Destination $helpers
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Host.cs') -Destination (Join-Path $dir 'App.xaml.cs')
    dotnet build (Join-Path $dir 'BabyAI.Desktop.csproj') -c Release -p:Platform=x64 -r win-x64 -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw 'WinUI fixture build failed' }
    $exe = Get-ChildItem -LiteralPath (Join-Path $dir 'bin/x64/Release') -Filter 'BabyAI.Desktop.exe' -Recurse | Select-Object -First 1
    $process = Start-Process -FilePath $exe.FullName -WindowStyle Hidden -WorkingDirectory $dir -PassThru
    if (-not $process.WaitForExit(30000)) {
        $process.Kill()
        $process.WaitForExit()
        throw 'WinUI fixture timed out'
    }
    Get-Content -LiteralPath (Join-Path $dir 'result.txt')
    if ($process.ExitCode -ne 0) { throw "WinUI fixture failed with code $($process.ExitCode)" }
}
finally {
    if (Test-Path -LiteralPath $sandbox) {
        $actual = (Resolve-Path -LiteralPath $sandbox).Path
        if ($actual -eq [System.IO.Path]::GetFullPath((Join-Path $temporary $testName)) -and
            (Split-Path -Leaf $actual) -eq $testName) {
            Remove-Item -LiteralPath $actual -Recurse -Force
        }
    }
}
