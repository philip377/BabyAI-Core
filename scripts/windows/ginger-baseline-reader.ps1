# Library only. A trusted, single-use host preloads the frame parser, window
# factory and packet encoder. The frame carries no command or dependency path.
function Invoke-GingerBaselineRead {
    [CmdletBinding()]
    param([Parameter(Mandatory)][IO.Stream]$Source)
    Set-StrictMode -Version Latest
    $ErrorActionPreference='Stop'
    $WarningPreference='Stop'
    $InformationPreference='Continue'
    $ProgressPreference='SilentlyContinue'
    $session=$null
    $packet=$null
    $unexpected=$false
    $rpcFailure=$false
    try {
        $request=[GingerBaselineInput]::Read($Source)
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $budget=$request.DeadlineUtcTicks-[DateTime]::UtcNow.Ticks
        if($budget -le 0){throw 'Expired'}
        $fields=@{
            SessionId=$request.SessionId; SessionRoot=$request.SessionRoot; ProcessId=$request.ProcessId
            StartedUtcTicks=$request.StartedUtcTicks; MainHandle=$request.MainHandle; TableHandle=$request.TableHandle
            DocumentNumber=$request.DocumentNumber; SupplierName=$request.SupplierName
            RowCount=$request.RowCount; DeadlineUtcTicks=$request.DeadlineUtcTicks
        }
        try {
            # Collect as each object arrives. A later error must not lose the
            # handle of a session already emitted by the factory.
            New-GingerBaselineTabSession @fields *>&1 | ForEach-Object {
                if($_ -isnot [GingerMenuAccess+BaselineTabSession]){$unexpected=$true}
                elseif($null -eq $session){$session=$_}
                else {
                    $unexpected=$true
                    if(![object]::ReferenceEquals($_,$session)){$_.Dispose()}
                }
            }
            if($unexpected -or $null -eq $session){throw 'Invalid session'}
            if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
            $session.VerifyRequest($request.SessionId,$request.SessionRoot,$request.ProcessId,
                $request.StartedUtcTicks,$request.MainHandle,$request.TableHandle,$request.DocumentNumber,
                $request.SupplierName,$request.RowCount,$request.DeadlineUtcTicks)
            if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
            try {
                Read-GingerBaselinePacket -Session $session *>&1 | ForEach-Object {
                    if($null -ne $packet -or $_ -isnot [string]){$unexpected=$true}
                    else {$packet=$_}
                }
            } catch {
                # Only an actual method invocation in the packet read can
                # report this error. Never search arbitrary exception chains.
                if($unexpected -or $null -ne $packet -or
                   $_.Exception -isnot [Management.Automation.MethodInvocationException]){throw}
                $cause=$_.Exception.InnerException
                $stopped='GingerProductReadStoppedException' -as [type]
                if($null -eq $cause -or $cause.HResult -ne 0x80010100 -or
                   $null -ne $cause.InnerException -or
                   ($cause -isnot [Runtime.InteropServices.COMException] -and
                    ($null -eq $stopped -or $cause -isnot $stopped))){throw}
                $rpcFailure=$true
            }
            if(!$rpcFailure){
                if($unexpected -or $null -eq $packet -or $packet.Length -lt 2 -or $packet.Length -gt 3999998 -or
                   $packet[0] -ne '{' -or $packet[-1] -ne '}' -or $packet -match '[\x00-\x1F]'){throw 'Invalid packet'}
                if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
                $session.VerifyResponse($packet,$request.SessionId,$request.SessionRoot,$request.ProcessId,
                    $request.StartedUtcTicks,$request.MainHandle,$request.TableHandle,$request.DocumentNumber,
                    $request.SupplierName,$request.RowCount,$request.DeadlineUtcTicks)
            }
        }finally{
            if($null -ne $session){$session.Dispose()}
        }
        if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
        if(!$rpcFailure){return $packet}
    }catch{
        # No partial pipeline result, raw parser exception or PowerShell stack.
        throw 'Ginger baseline read failed'
    }
    # Cleanup and deadline checks must succeed before the numeric refusal
    # can leave the reader. Do not retain the original exception as InnerException.
    throw [Runtime.InteropServices.COMException]::new('Ginger baseline read failed',0x80010100)
}
