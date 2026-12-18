# Windows PowerShell 5.1, one process per reservation. The parent compares all
# seven files to its embedded copies and holds them open until this child exits.
try {
    Set-StrictMode -Version Latest
    $ErrorActionPreference='Stop'
    $WarningPreference='Stop'
    $InformationPreference='Continue'
    $ProgressPreference='SilentlyContinue'
    if($args.Count -ne 0 -or $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1 -or
       ![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected -or ![Console]::IsErrorRedirected){
        throw 'Invalid invocation'
    }
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $response=$null
    $status=@{RpcFailure=$false}
    & {
        # Never dot-source the navigation command or run a prefix of that file.
        # Extract one literal C# declaration and one top-level function by name.
        $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-navigation.ps1'),$utf8)
        $tokens=$null
        $errors=$null
        $ast=[Management.Automation.Language.Parser]::ParseInput($source,[ref]$tokens,[ref]$errors)
        if($errors.Count -or !$ast.EndBlock){throw 'Invalid declarations'}
        $type=$null
        $encoder=$null
        foreach($statement in $ast.EndBlock.Statements){
            if($statement -is [Management.Automation.Language.FunctionDefinitionAst] -and
               $statement.Name -ceq 'Read-GingerBaselinePacket'){
                if($encoder -or $statement.IsFilter -or $statement.IsWorkflow){throw 'Invalid encoder'}
                $encoder=$statement
            }
            if($statement -isnot [Management.Automation.Language.PipelineAst] -or
               $statement.PipelineElements.Count -ne 1){continue}
            $command=$statement.PipelineElements[0]
            if($command -isnot [Management.Automation.Language.CommandAst] -or
               $command.GetCommandName() -cne 'Add-Type'){continue}
            $parts=$command.CommandElements
            if($parts.Count -lt 3 -or $parts[-2].Extent.Text -cne '-TypeDefinition'){continue}
            $literal=$parts[-1]
            if($type -or $literal -isnot [Management.Automation.Language.StringConstantExpressionAst] -or
               $literal.StringConstantType -ne 'SingleQuotedHereString'){throw 'Invalid type'}
            $type=$literal.Value
        }
        if(!$type -or !$encoder -or ('GingerMenuAccess' -as [type])){throw 'Missing or duplicate definitions'}
        Add-Type -AssemblyName Accessibility
        Add-Type -AssemblyName System.Drawing
        Add-Type -AssemblyName Microsoft.VisualBasic
        $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
        Add-Type -ReferencedAssemblies @((Join-Path $framework 'System.dll'),(Join-Path $framework 'System.Core.dll'),
            [Accessibility.IAccessible].Assembly.Location,[Microsoft.VisualBasic.Interaction].Assembly.Location,
            [Drawing.Bitmap].Assembly.Location) -TypeDefinition $type
        . ([scriptblock]::Create($encoder.Extent.Text))
        . (Join-Path $PSScriptRoot 'ginger-baseline-input.ps1')
        . (Join-Path $PSScriptRoot 'ginger-baseline-window.ps1')
        . (Join-Path $PSScriptRoot 'ginger-baseline-reader.ps1')
        $stream=[Console]::OpenStandardInput()
        try {Invoke-GingerBaselineRead -Source $stream}
        catch {
            if($_.Exception -isnot [Runtime.InteropServices.COMException] -or
               $_.Exception.HResult -ne 0x80010100 -or $null -ne $_.Exception.InnerException){throw}
            $status.RpcFailure=$true
        } finally {$stream.Dispose()}
    } *>&1 | ForEach-Object {
        if($null -ne $response -or $_ -isnot [string]){throw 'Extra output'}
        $response=$_
    }
    if($status.RpcFailure){
        if($null -ne $response){throw 'Unexpected packet'}
        exit 42
    }
    if([string]::IsNullOrEmpty($response)){throw 'Missing packet'}
    # Validate the entire string before writing any bytes. Avoid the shell's
    # encoding, formatting, BOM and automatic trailing line terminators.
    $bytes=$utf8.GetBytes($response)
    $output=[Console]::OpenStandardOutput()
    $output.Write($bytes,0,$bytes.Length)
    $output.Flush()
    exit 0
} catch {
    try {
        $message=[Text.Encoding]::ASCII.GetBytes('Ginger baseline read failed')
        $failure=[Console]::OpenStandardError()
        $failure.Write($message,0,$message.Length)
        $failure.Flush()
    } catch {}
    exit 1
}
