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
            Read-GingerBaselinePacket -Session $session *>&1 | ForEach-Object {
                if($null -ne $packet -or $_ -isnot [string]){$unexpected=$true}
                else {$packet=$_}
            }
            if($unexpected -or $null -eq $packet -or $packet.Length -lt 2 -or $packet.Length -gt 3999998 -or
               $packet[0] -ne '{' -or $packet[-1] -ne '}' -or $packet -match '[\x00-\x1F]'){throw 'Invalid packet'}
            if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
            $session.VerifyResponse($packet,$request.SessionId,$request.SessionRoot,$request.ProcessId,
                $request.StartedUtcTicks,$request.MainHandle,$request.TableHandle,$request.DocumentNumber,
                $request.SupplierName,$request.RowCount,$request.DeadlineUtcTicks)
        }finally{
            if($null -ne $session){$session.Dispose()}
        }
        if($clock.Elapsed.Ticks -ge $budget -or [DateTime]::UtcNow.Ticks -ge $request.DeadlineUtcTicks){throw 'Expired'}
        return $packet
    }catch{
        # No partial pipeline result, raw parser exception or PowerShell stack.
        throw 'Ginger baseline read failed'
    }
}
