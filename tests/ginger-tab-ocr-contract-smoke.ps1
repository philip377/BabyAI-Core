# Static checks only. Never import the adapter or instantiate WinRT.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$scripts=Join-Path $PSScriptRoot '../scripts/windows'
$desktop=Join-Path $PSScriptRoot '../desktop/BabyAI.Desktop'
$name='ginger-tab-ocr.ps1'
$library='ginger-baseline-window.ps1'
$inputLibrary='ginger-baseline-input.ps1'
$readerLibrary='ginger-baseline-reader.ps1'
$hostScript='ginger-baseline-host.ps1'
$launcher='GingerBaselineHost.cs'
$capture='GingerBaselineCapture.cs'
$observer='GingerBaselineObserver.cs'
$platform='GingerBaselineWindows.cs'
$lease='GingerBaselineLease.cs'
$fileLock='GingerBaselineFileLock.cs'
$view='GingerBaselineView.cs'
$composed='GingerBaselineViewSource.cs'
$tabs='GingerBaselineTabs.cs'
$document='GingerBaselineDocument.cs'
$documentHost='ginger-document-host.cs'
$documentSource='ginger-document-source.cs'
$grid='GingerBaselineGrid.cs'
$gridPacket='GingerGridPacket.cs'
$observation='GingerObservationRequest.cs'
$gridHost='ginger-grid-host.ps1'
$gridSource='ginger-grid-source.cs'
$tabsHost='ginger-tabs-host.ps1'
$tabsNative='ginger-tabs-source.cs'
$tabsReader='GingerBaselineTabSource.cs'
$tabsPacket='GingerTabsPacket.cs'
$channel='ginger-evidence-channel.cs'
$evidenceWindows='ginger-evidence-windows.cs'
$bundle=@($tabsHost,$tabsNative,$gridHost,$gridSource,$channel,$evidenceWindows,$hostScript,$inputLibrary,$library,$readerLibrary,'ginger-navigation.ps1','ginger-tab-imaging.ps1',$name,$documentHost,$documentSource)
$path=Join-Path $scripts $name
$tokens=$null
$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if($errors.Count -or !$ast){throw 'Memory OCR adapter is missing or does not parse'}
$source=$ast.Extent.Text -replace '(?m)^\s*(?:#|//).*$', ''
$compact=$source -replace '\s+',''
foreach($required in @('GenerateInMemory=$true','MemoryStream','Windows.Media.Ocr',
        'Func<byte[],CancellationToken,Task<string>>','GetRuntimeDirectory()','SystemDirectory',
        'WinMetadata','.winmd','ReferencedAssemblies')){
    if(!$compact.Contains($required)){throw "Missing OCR contract element: $required"}
}
# Guard against accidental dependencies, diagnostics and desktop interaction.
foreach($forbidden in @(
    'https?://|System\.Net\b|Invoke-(?:WebRequest|RestMethod)|WebClient|HttpClient',
    'DllImport|CopyFromScreen|GetWindowDC|BitBlt|SendInput|SendKeys|mouse_event|SetCursorPos',
    'Start-Process|Invoke-Expression|Get-Process|Add-Content|Set-Content|Out-File|Start-Transcript',
    'Write-(?:Host|Verbose|Debug|Information|Output|Warning)|(?:Console|Trace|Debug)\.Write',
    'FileStream|StreamWriter|File\]?\s*(?:::|\.)\s*(?:Write|Append|Open|Create)|StorageFile|\.Save\s*\(',
    '\$env:|\$PSScriptRoot|[a-z]:[\\/]|ginger-(?:windows-ocr|new-matching-tab|navigation|baseline-window)\.ps1')){
    if($source -match $forbidden){throw "Unexpected OCR dependency or output: $forbidden"}
}
# The full reader can reach the adapter only through its inert factory.
$lib=[Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $library),[ref]$tokens,[ref]$errors)
if($errors.Count -or !$lib -or !$lib.EndBlock -or $lib.ParamBlock -or $lib.BeginBlock -or
   $lib.ProcessBlock -or $lib.DynamicParamBlock -or $lib.EndBlock.Traps){
    throw 'Expected a library of function definitions only'
}
$functions=@($lib.EndBlock.Statements)
foreach($function in $functions){
    if($function -isnot [Management.Automation.Language.FunctionDefinitionAst]){
        throw 'Top-level execution in baseline window library'
    }
}
$factory=@($functions | Where-Object Name -eq 'New-GingerBaselineTabSession')
if($factory.Count -ne 1 -or $functions.Count -ne 1){throw 'Expected one baseline session factory'}
$arguments=@($factory[0].Parameters)
if($factory[0].Body.ParamBlock){$arguments+=@($factory[0].Body.ParamBlock.Parameters)}
$allowed=@('SessionId','SessionRoot','ProcessId','StartedUtcTicks','MainHandle','TableHandle',
    'DocumentNumber','SupplierName','RowCount','DeadlineUtcTicks')
$names=@(foreach($parameter in $arguments){if($null -ne $parameter){$parameter.Name.VariablePath.UserPath}})
if(Compare-Object $allowed $names){throw 'Unexpected session factory parameters'}
$body=$lib.Extent.Text -replace '(?m)^\s*(?:#|//).*$', ''
if($body -notmatch 'GingerTabImageSource' -or $body -notmatch 'GingerTabOcr(?:\]\s*::|\.)\s*ReadPng' -or
   $body -notmatch '\.ReadBoundPixels\s*,\s*\$images\.ReadLabel' -or $body -match 'ReadPacket|Read-GingerBaselinePacket'){
    throw 'Missing bound image source or in-memory OCR delegate'
}
foreach($helper in 'ginger-tab-imaging.ps1',$name){
    if($body -notmatch ('\$PSScriptRoot\b[^\r\n;]*[''"]'+[regex]::Escape($helper)+'[''"]')){
        throw "Expected a fixed packaged dependency: $helper"
    }
}
foreach($forbidden in @(
    'CopyFromScreen|PrintWindow|SendInput|SendKeys|mouse_event|SetCursorPos|ClickVerifiedTab|ActivateForRead',
    'Start-Process|Invoke-Expression|Invoke-(?:WebRequest|RestMethod)|System\.Net\b|ginger-match-once',
    'Out-File|Add-Content|Set-Content|Start-Transcript|File\]?\s*(?:::|\.)\s*(?:Write|Append|Create)|\.Save\s*\(')){
    if($body -match $forbidden){throw "Unexpected action in baseline window library: $forbidden"}
}
# The in-memory fixture replaces this one native copy. Keep its origin and
# size bounded in the production implementation as well.
$navigation=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-navigation.ps1'))
$start=$navigation.IndexOf('private static bool CopyTabBits(',[StringComparison]::Ordinal)
$end=$navigation.IndexOf('private static GingerProductRow[] ReadStableProductRows(',[StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing native tab source boundary'}
$native=($navigation.Substring($start,$end-$start) -replace '(?m)//.*$', '') -replace '\s+',''
if($native -match 'CopyFromScreen|PrintWindow|GetDC\(|GetWindowDC|SendInput|CreateDC|StretchBlt|\.Save\(' -or
   [regex]::Matches($native,'BitBlt\(').Count -ne 1 -or
   [regex]::Matches($native,'GetDCEx\(').Count -ne 1 -or
   !$native.Contains('BitBlt(dest,0,0,width,height,dc,0,0,0x00CC0020)') -or
   !$native.Contains('GetDCEx(hwnd,IntPtr.Zero,0x1B)') -or
   !$native.Contains('intwidth=image.Width,height=image.Height;') -or
   !$native.Contains('privatebyte[]ReadTab(GingerTabCandidatet)')){
    throw 'Tab source must use only the verified child window at local origin'
}
[xml]$project=[IO.File]::ReadAllText((Join-Path $desktop 'BabyAI.Desktop.csproj'))
foreach($helper in $bundle){
    $entries=@(foreach($node in $project.SelectNodes('/Project/ItemGroup/Content')){
        foreach($part in $node.GetAttribute('Include').Split(';')){
            if($part.Trim().Replace('/','\') -ieq ('..\..\scripts\windows\'+$helper)){$node}
        }
    })
    if($entries.Count -ne 1 -or $entries[0].Link -cne 'Ginger\%(Filename)%(Extension)' -or
       $entries[0].CopyToOutputDirectory -cne 'PreserveNewest' -or
       $entries[0].CopyToPublishDirectory -cne 'PreserveNewest'){
        throw "Expected one Ginger build and publish binding: $helper"
    }
}
# The desktop and the smoke harness must never share a platform or provider.
# Inspect both project descriptions without loading either assembly.
[xml]$smokeProject=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'GingerDiagnostics.Smoke/GingerDiagnostics.Smoke.csproj'))
foreach($testBuild in $false,$true){
    $build=if($testBuild){$smokeProject}else{$project}
    $prefix=if($testBuild){'fixtures/'}else{'../../scripts/windows/'}
    $bindings=@(foreach($node in $build.SelectNodes('/Project/ItemGroup/_BaselinePackage')){
        foreach($item in $node.GetAttribute('Include').Replace('\','/').Split(';')){
            if($item -match '(?:^|/)ginger-(?:document-source|evidence-windows)\.cs$'){$item}
        }
    })
    if((Compare-Object @("$prefix$documentSource","$prefix$evidenceWindows") $bindings -CaseSensitive)){
        throw 'Document package must use only the two providers for its own build'
    }
}
[xml]$props=[IO.File]::ReadAllText((Join-Path $desktop 'GingerBaselineHost.props'))
$docBuild=$props.SelectSingleNode('/Project/Target[@Name="BuildGingerDocumentReaders"]')
if(!$docBuild -or $docBuild.SelectNodes('Csc').Count -ne 1 -or
   $docBuild.Csc.Sources -cne '@(_DocSource)' -or $docBuild.Csc.References -cne '@(_DocReference)' -or
   $docBuild.Csc.MainEntryPoint -cne 'GingerDocumentWorker' -or $docBuild.Csc.TargetType -cne 'exe' -or
   $docBuild.Csc.Platform -cne '%(_DocCpu.Identity)' -or
   $docBuild.Csc.NoConfig -ne 'true' -or $docBuild.Csc.NoStandardLib -ne 'true' -or
   $docBuild.Csc.OutputAssembly -cne '$(_DocOut)GingerDocument.%(_DocCpu.Identity).exe'){
    throw 'The precompiled field reader must use the fixed build inputs and entry point'
}
# The shared protocol and entry point must be identical. Only production
# builds may compile native controls or reference the Accessibility assembly.
$inputs=@(foreach($node in $props.SelectNodes('//_DocSource|//_DocCpu|//_DocReference')){
    $condition=$node.GetAttribute('Condition').Replace("'","") -replace '\s+',''
    foreach($item in $node.GetAttribute('Include').Replace('\','/').Split(';')){
        $node.LocalName+'|'+$condition+'|'+$item
    }
})
$expected=@(
    '_DocCpu||x86','_DocCpu||x64',
    '_DocSource||$(_DocRoot)ginger-evidence-channel.cs','_DocSource||$(_DocRoot)ginger-document-host.cs',
    '_DocSource|$(MSBuildProjectName)==BabyAI.Desktop|$(_DocRoot)ginger-evidence-windows.cs',
    '_DocSource|$(MSBuildProjectName)==BabyAI.Desktop|$(_DocRoot)ginger-document-source.cs',
    '_DocSource|$(MSBuildProjectName)==GingerDiagnostics.Smoke|fixtures/ginger-evidence-windows.cs',
    '_DocSource|$(MSBuildProjectName)==GingerDiagnostics.Smoke|fixtures/ginger-document-source.cs',
    '_DocReference||$(_DocFramework)mscorlib.dll','_DocReference||$(_DocFramework)System.dll',
    '_DocReference||$(_DocFramework)System.Core.dll',
    '_DocReference|$(MSBuildProjectName)==BabyAI.Desktop|$(_DocFramework)Accessibility.dll'
)
if(Compare-Object $expected $inputs -CaseSensitive){throw 'Unexpected field reader source, CPU or dependency'}
$resource=$docBuild.SelectSingleNode('ItemGroup/EmbeddedResource[@Include="@(_DocArtifact)"]')
$content=$docBuild.SelectSingleNode('ItemGroup/Content[@Include="@(_DocArtifact)"]')
if(!$resource -or !$content -or
   $resource.LogicalName -cne 'UNIX.Ginger.Document.%(Filename)%(Extension)' -or
   $content.Link -cne 'Ginger\Document\%(Filename)%(Extension)' -or
   $content.CopyToOutputDirectory -cne 'Always' -or $content.CopyToPublishDirectory -cne 'Always' -or
   $docBuild.Copy.SourceFiles -cne '$(_DocRoot)ginger-document.config' -or
   $docBuild.Copy.DestinationFiles -cne '$(_DocOut)GingerDocument.%(_DocCpu.Identity).exe.config'){
    throw 'The packaged reader and its runtime configuration must be bound to embedded copies'
}
$config=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-document.config'))
if($config -notmatch '<loadFromRemoteSources enabled="false"\s*/>' -or
   $config -match 'assemblyBinding|codeBase|probing|appDomainManager|configSource|<!DOCTYPE'){
    throw 'Unexpected field reader dependency redirection'
}
# The decoder remains independent of the window factory and diagnostics.
$receiver=[IO.File]::ReadAllText((Join-Path $scripts $inputLibrary))
if($receiver -match 'Get-Process|Start-Process|DllImport|System\.Net|GingerMenuAccess|GingerTabOcr|New-GingerBaselineTabSession|Read-GingerBaselinePacket|OpenStandardInput|Write-Host|Out-File|Set-Content|FileStream|\$env:'){
    throw 'Baseline frame decoder must be isolated'
}
# Only the inert reader may connect the decoder to the session factory.
$reader=[Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $readerLibrary),[ref]$tokens,[ref]$errors)
if($errors.Count -or !$reader -or !$reader.EndBlock -or $reader.ParamBlock -or $reader.BeginBlock -or
   $reader.ProcessBlock -or $reader.DynamicParamBlock -or $reader.EndBlock.Traps -or $reader.UsingStatements.Count -or
   $reader.EndBlock.Statements.Count -ne 1){
    throw 'Expected an isolated baseline reader definition'
}
$entry=$reader.EndBlock.Statements[0]
if($entry -isnot [Management.Automation.Language.FunctionDefinitionAst] -or $entry.IsFilter -or
   $entry.Name -ne 'Invoke-GingerBaselineRead' -or $entry.Body.DynamicParamBlock){
    throw 'Unexpected baseline reader entry point'
}
$parameters=@($entry.Parameters)
if($entry.Body.ParamBlock){$parameters+=@($entry.Body.ParamBlock.Parameters)}
$parameters=@($parameters | Where-Object { $null -ne $_ })
if($parameters.Count -ne 1 -or $parameters[0].Name.VariablePath.UserPath -ne 'Source' -or
   $parameters[0].StaticType -ne [IO.Stream] -or $parameters[0].DefaultValue){
    throw 'Only an explicit input stream may be supplied to the reader'
}
$commands=@($reader.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true))
$allowedCommands=@('Set-StrictMode','ForEach-Object','New-GingerBaselineTabSession','Read-GingerBaselinePacket')
foreach($command in $commands){
    if($command.InvocationOperator -ne [Management.Automation.Language.TokenKind]::Unknown -or
       $command.GetCommandName() -notin $allowedCommands){
        throw 'Unexpected command or import in baseline reader'
    }
}
$redirects=$reader.FindAll({param($n) $n -is [Management.Automation.Language.RedirectionAst]},$true)
foreach($redirect in $redirects){
    if($redirect -isnot [Management.Automation.Language.MergingRedirectionAst] -or
       $redirect.FromStream -ne 'All' -or $redirect.ToStream -ne 'Output'){
        throw 'The reader may only merge diagnostics into the checked pipeline'
    }
}
foreach($required in 'New-GingerBaselineTabSession','Read-GingerBaselinePacket'){
    $calls=@($commands | Where-Object { $_.GetCommandName() -eq $required })
    if($calls.Count -ne 1 -or $calls[0].Redirections.Count -ne 1){
        throw "Expected one call with merged diagnostics for $required"
    }
}
$methods=@($reader.FindAll({param($n) $n -is [Management.Automation.Language.InvokeMemberExpressionAst]},$true))
$allowedMethods=@('Read','StartNew','VerifyRequest','VerifyResponse','ReferenceEquals','Dispose','GetByteCount')
foreach($method in $methods){
    if($method.Member -isnot [Management.Automation.Language.StringConstantExpressionAst] -or
       $method.Member.Value -notin $allowedMethods){
        throw 'Unexpected method or dynamic invocation in baseline reader'
    }
}
foreach($required in 'Read','VerifyRequest','VerifyResponse'){
    if(@($methods | Where-Object { $_.Member.Value -eq $required }).Count -ne 1){
        throw "Expected one baseline reader method call to $required"
    }
}
$packet=$commands | Where-Object { $_.GetCommandName() -eq 'Read-GingerBaselinePacket' }
$verifyRequest=$methods | Where-Object { $_.Member.Value -eq 'VerifyRequest' }
$verifyResponse=$methods | Where-Object { $_.Member.Value -eq 'VerifyResponse' }
if($verifyRequest.Expression -isnot [Management.Automation.Language.VariableExpressionAst] -or
   $verifyRequest.Expression.Extent.Text -ne $verifyResponse.Expression.Extent.Text -or
   $verifyRequest.Extent.StartOffset -gt $packet.Extent.StartOffset -or
   $verifyResponse.Extent.StartOffset -lt $packet.Extent.StartOffset){
    throw 'The request and response checks must bracket the packet read'
}
# Besides the checked session, a malformed factory may emit extra sessions.
$release=@($methods | Where-Object {
    $_.Member.Value -eq 'Dispose' -and $_.Expression.Extent.Text -eq $verifyRequest.Expression.Extent.Text
})
if($release.Count -ne 1){throw 'Expected one release of the checked session'}
$guard=$release[0].Parent
while($guard -and !($guard -is [Management.Automation.Language.TryStatementAst] -and $guard.Finally -and
                    $release[0].Extent.StartOffset -ge $guard.Finally.Extent.StartOffset)){$guard=$guard.Parent}
if(!$guard){
    throw 'The reader must release its session in finally'
}
$read=$methods | Where-Object { $_.Member.Value -eq 'Read' }
if(!$read.Static -or $read.Expression -isnot [Management.Automation.Language.TypeExpressionAst] -or
   $read.Expression.TypeName.FullName -ne 'GingerBaselineInput' -or $read.Arguments.Count -ne 1 -or
   $read.Arguments[0] -isnot [Management.Automation.Language.VariableExpressionAst] -or
   $read.Arguments[0].VariablePath.UserPath -ne 'Source'){
    throw 'The decoder must read only the supplied stream'
}
# Inspect the child without running it. Only three fixed libraries and the
# packet encoder may be dot-sourced. Never execute the navigation script.
$hostTree=[Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $hostScript),[ref]$tokens,[ref]$errors)
if($errors.Count -or !$hostTree -or $hostTree.ParamBlock -or $hostTree.DynamicParamBlock -or $hostTree.UsingStatements.Count){
    throw 'Expected a standalone baseline host without parameters'
}
$hostCode=($hostTree.Extent.Text -replace '(?m)^\s*#.*$', '') -replace '\s+',''
if($hostCode -notmatch 'if\(\$args\.Count\b' -or
   $hostCode -match '\$env:|Invoke-Expression|Get-Process|Start-Process|SendInput|SendKeys|Open-GingerPriceList' -or
   $hostCode -notmatch 'Parser\]::ParseInput\(' -or $hostCode -notmatch 'SingleQuotedHereString' -or
   $hostCode -notmatch 'Read-GingerBaselinePacket'){
    throw 'Expected an argument guard and static navigation definitions only'
}
$calls=@($hostTree.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true))
$imports=@(foreach($call in $calls){
    if($call.InvocationOperator -eq 'Dot'){
        if($call.CommandElements.Count -ne 1){throw 'Unexpected baseline import arguments'}
        $call.CommandElements[0].Extent.Text -replace '\s+',''
    }elseif($call.InvocationOperator -eq 'Ampersand' -and
            $call.CommandElements[0] -isnot [Management.Automation.Language.ScriptBlockExpressionAst]){
        throw 'Unexpected dynamic command in baseline host'
    }elseif($call.GetCommandName() -match '\.ps1$|^(?:iex|gps|powershell|pwsh|cmd)(?:\.exe)?$'){
        throw 'Unexpected external command in baseline host'
    }
})
$expected=@('([scriptblock]::Create($encoder.Extent.Text))')
foreach($helper in $inputLibrary,$library,$readerLibrary){
    $expected+=('(Join-Path$PSScriptRoot''{0}'')' -f $helper)
}
if(Compare-Object $expected $imports){throw 'Unexpected baseline host imports'}
$readCalls=@($calls | Where-Object { $_.GetCommandName() -eq 'Invoke-GingerBaselineRead' })
if($readCalls.Count -ne 1 -or
   (($readCalls[0].CommandElements | ForEach-Object {$_.Extent.Text}) -join ' ') -ine 'Invoke-GingerBaselineRead -Source $stream'){
    throw 'The host may invoke its reader once with the input stream only'
}
$hostMethods=@($hostTree.FindAll({param($n) $n -is [Management.Automation.Language.InvokeMemberExpressionAst]},$true))
$scriptBlocks=@($hostMethods | Where-Object { $_.Expression.Extent.Text -eq '[scriptblock]' })
if($scriptBlocks.Count -ne 1 -or ($scriptBlocks[0].Extent.Text -replace '\s+','') -ine '[scriptblock]::Create($encoder.Extent.Text)'){
    throw 'Only the checked packet encoder may be compiled as a script block'
}
$fileReads=@($hostMethods | Where-Object { $_.Member.Extent.Text -eq 'ReadAllText' })
if($fileReads.Count -ne 1 -or ($fileReads[0].Extent.Text -replace '\s+','') -ine
   '[IO.File]::ReadAllText((Join-Path$PSScriptRoot''ginger-navigation.ps1''),$utf8)' -or
   @($hostMethods | Where-Object { $_.Member.Extent.Text -eq 'OpenStandardInput' }).Count -ne 1){
    throw 'The host must read only the packaged navigation source and a single stdin stream'
}
# The single-use capture may call the fixed host. No live command, agent or
# desktop route may instantiate the capture, use the launcher or run the child.
$captureSource=[IO.File]::ReadAllText((Join-Path $desktop $capture))
foreach($required in @('GingerBaselineHost\.RunAsync\(', 'new\s+GingerBaselineRequest\(',
        'new\s+GingerBaselineStore\(', '\.PublishAsync\(', '\.ReadVerified\(')){
    if([regex]::Matches($captureSource,$required).Count -ne 1){
        throw "Unexpected number of capture operations: $required"
    }
}
if($captureSource -match '\.GetAwaiter\(|\.Result\b|\.Wait\(|\.ps1\b|ProcessStartInfo|DllImport|GingerDiagnostics\.|GingerBaselineHost\.(?!RunAsync\()'){
    throw 'The async capture must use only the fixed host without synchronous waits or native calls'
}
$observerSource=[IO.File]::ReadAllText((Join-Path $desktop $observer))
$platformSource=[IO.File]::ReadAllText((Join-Path $desktop $platform))
if($observerSource -match 'DllImport|LibraryImport|GingerBaselineWindows|GingerBaselineRequest|GingerBaselineStore' -or
   ($observerSource+$platformSource) -match 'SendMessage|PostMessage|SendInput|SetForeground|ReadProcessMemory|GetDC\(|GingerDesktopSession|ProcessStartInfo|\.ps1\b|GingerDiagnostics\.'){
    throw 'The observer may use only independent metadata and evidence'
}
$approved=@('OpenProcess','GetProcessId','GetProcessTimes','GetExitCodeProcess','IsWow64Process',
    'QueryFullProcessImageNameW','GetWindowThreadProcessId','GetAncestor','GetClassNameW','GetLastActivePopup',
    'GetForegroundWindow','IsWindowVisible','IsWindowEnabled','IsIconic','IsChild')
$imports=@([regex]::Matches($platformSource,'\bextern\s+\w+\s+(\w+)\(') | ForEach-Object {$_.Groups[1].Value})
if((Compare-Object $approved $imports) -or $platformSource -match 'EntryPoint|LibraryImport|NativeLibrary' -or
   [regex]::Matches($platformSource,'DllImport\(').Count -ne $approved.Count -or
   $platformSource -notmatch 'QueryLimitedInformation = 0x1000;' -or
   [regex]::Matches($platformSource,'OpenProcess\(QueryLimitedInformation, false,').Count -ne 2){
    throw 'Unexpected process rights or native functions in read-only observation'
}
$leaseSource=[IO.File]::ReadAllText((Join-Path $desktop $lease))
$lockSource=[IO.File]::ReadAllText((Join-Path $desktop $fileLock))
if(($leaseSource+$lockSource) -match 'LocalApplicationData|GetFolderPath|GetEnvironmentVariable|GingerDesktopSession|GingerBaselineRequest|GingerBaselineStore|GingerBaselineCapture|GingerDiagnostics\.|ProcessStartInfo|\.ps1\b|user32|WriteFile|ReadFile|DeleteFile|File\.(?:Write|Read|Delete)' -or
   $leaseSource -match 'DllImport|LibraryImport|NativeLibrary' -or
   $lockSource -match 'LibraryImport|NativeLibrary' -or
   [regex]::Matches($lockSource,'DllImport\(').Count -ne 4 -or
   [regex]::Matches($lockSource,'DllImport\("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx",').Count -ne 3 -or
   [regex]::Matches($lockSource,'extern SafeFileHandle CreateFileW\(').Count -ne 1 -or
   [regex]::Matches($lockSource,'Path\.Combine\(directory, "ginger-desktop\.lock"\)').Count -ne 1 -or
   [regex]::Matches($lockSource,'Open\(path, ReadWrite, 0, OpenAlways, OpenReparsePoint\)').Count -ne 1){
    throw 'Unexpected authority, profile lookup or file access in the isolated lease'
}
$viewSource=[IO.File]::ReadAllText((Join-Path $desktop $view))
$tabSource=[IO.File]::ReadAllText((Join-Path $desktop $tabs))
if(($viewSource+$tabSource) -match 'DllImport|LibraryImport|NativeLibrary|GetEnvironmentVariable|GingerDesktopSession|GingerDiagnostics\.|GingerBaselineRequest|GingerBaselineStore|GingerBaselineWindows|GingerBaselineCapture|GingerBaselineHost|ProcessStartInfo|\.ps1\b|\b(?:File|Directory|HttpClient|WebClient|Process|Thread|Task|Bitmap|IAccessible|AutomationElement)\s*\.|get_accValue|WriteFile|ReadFile|SendInput|GetDC\('){
    throw 'Only in-memory evidence may be checked in the isolated view and tab validators'
}
# The three observation workers each compile the shared channel, the fixed
# platform and one provider. No navigation declarations or full reader packet.
$channelCode=[IO.File]::ReadAllText((Join-Path $scripts $channel))
$nativePlatform=[IO.File]::ReadAllText((Join-Path $scripts $evidenceWindows))
$parentChannel=[IO.File]::ReadAllText((Join-Path $desktop $observation))
if([regex]::Matches($channelCode,'Console\.OpenStandardInput\(').Count -ne 1 -or
   ($channelCode+$nativePlatform) -match 'get_acc|AccessibleChildren|GingerGridSource|GingerDocumentSource'){
    throw 'The shared code may not read control contents or activate a provider'
}
# Grid and tabs still compile their providers in their own PowerShell hosts.
function Read-GingerScriptWorker([string]$part,[string]$provider){
    $tokens=$null
    $errors=$null
    $worker="ginger-$part-host.ps1"
    $tree=[Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $worker),[ref]$tokens,[ref]$errors)
    if($errors.Count -or !$tree -or $tree.ParamBlock -or $tree.DynamicParamBlock -or $tree.UsingStatements.Count){
        throw 'Expected a standalone observation host without parameters'
    }
    $workerCode=$tree.Extent.Text
    $calls=@($tree.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true))
    $fixedImports=@(foreach($call in $calls){
        if($call.InvocationOperator -eq 'Dot'){
            if($part -ne 'tabs' -or $call.CommandElements.Count -ne 1){throw 'Unexpected worker import'}
            $call.CommandElements[0].Extent.Text -replace '\s+',''
        }elseif($call.InvocationOperator -ne 'Unknown' -or $call.GetCommandName() -notin @('Set-StrictMode','Join-Path','Add-Type')){
            throw 'Unexpected command in observation worker'
        }
    })
    if($part -eq 'tabs' -and ($fixedImports.Count -ne 2 -or
        $fixedImports[0] -cne '(Join-Path$PSScriptRoot''ginger-tab-imaging.ps1'')' -or
        $fixedImports[1] -cne '(Join-Path$PSScriptRoot''ginger-tab-ocr.ps1'')')){
        throw 'Only the two fixed imaging libraries can supply tab pixels and OCR'
    }
    if(
       $workerCode -notmatch '\$args\.Count -ne 0' -or
       [regex]::Matches($workerCode,'ReadAllText\(').Count -ne 3 -or
       [regex]::Matches($workerCode,'-TypeDefinition \(@\(\$channel,\$wire,\$platform,\$source\) -join \[Environment\]::NewLine\)').Count -ne 1){
        throw 'Unexpected observation worker compilation'
    }
    foreach($fixed in $channel,$evidenceWindows,$provider){
        $read='ReadAllText((Join-Path $PSScriptRoot '''+$fixed+'''),$utf8)'
        if(!$workerCode.Contains($read)){throw "Missing fixed source: $fixed"}
    }
    return $workerCode
}
foreach($part in 'document','grid','tabs'){
    $provider="ginger-$part-source.cs"
    $workerCode=if($part -eq 'document'){
        [IO.File]::ReadAllText((Join-Path $scripts $documentHost))
    }else{
        Read-GingerScriptWorker $part $provider
    }
    $native=[IO.File]::ReadAllText((Join-Path $scripts $provider))
    $readerFile=if($part -eq 'grid'){$grid}elseif($part -eq 'tabs'){$tabsReader}else{$document}
    $parent=[IO.File]::ReadAllText((Join-Path $desktop $readerFile))
    if(($channelCode+$nativePlatform+$parentChannel+$workerCode+$native+$parent) -match 'GingerBaselineRequest|GingerBaselineStore|GingerBaselineCapture|GingerDesktopSession|ginger-navigation|GetEnvironmentVariable|\$env:|SendInput|SendKeys|SendMessage|SetForegroundWindow|accDoDefaultAction|put_accValue|GetDC\(|GetWindowText|Read-GingerBaselinePacket|HttpClient|WebClient|File\.Write|WriteAllText|Process\.Start\('){
        throw 'An observation worker must remain separate from navigation, row data and writes'
    }
    if($part -eq 'document'){
        $entryCode=($workerCode -replace '(?m)//.*$', '') -replace '\s+',''
        $entryGuard='if(args.Length!=0||!Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected)'+
            'thrownewInvalidDataException();GingerDocumentReply.Run();return0;'
        if((Test-Path -LiteralPath (Join-Path $scripts 'ginger-document-host.ps1')) -or
           !$entryCode.Contains('[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.System32)]') -or
           $entryCode -notmatch 'staticclassGingerDocumentWorker\{' -or
           $entryCode -notmatch '\[STAThread\]publicstaticintMain\(string\[\]args\)' -or
           [regex]::Matches($entryCode,'Main\(').Count -ne 1 -or
           !$entryCode.Contains($entryGuard) -or
           [regex]::Matches($entryCode,'Console\.OpenStandardError\(').Count -ne 1 -or
           [regex]::Matches($entryCode,'GingerDocumentReply\.Run\(\);').Count -ne 1 -or
           [regex]::Matches($entryCode,'GingerObservationQuery\.Run\(').Count -ne 1 -or
           !$entryCode.Contains('GingerObservationQuery.Run("UNIXGD01","UNIXGD02",15,12288,') -or
           ($native+$workerCode) -match 'OpenStandardInput|OpenStandardOutput|Console\.(?:In|Out|Write|Read)|(?:Assembly|NativeLibrary)\.Load|DllImport\(|LibraryImport\(|ProcessStartInfo|File\.Read|\.ps1\b|GingerTabsSource' -or
           [regex]::Matches($workerCode,'GingerDocumentSource\.Read\(query, reply\);').Count -ne 1 -or
           [regex]::Matches($native,'\.get_accValue\(').Count -ne 1 -or
           $native -notmatch 'IsChild\(table, hwnd\)' -or ($native+$workerCode) -match 'AccessibleChildren|GingerGridSource'){
            throw 'Unexpected document field source'
        }
    }elseif($part -eq 'tabs'){
        $fixedCalls=@('GetClassNameW','GetWindowRect','GetParent','GetTopWindow','GetWindow','WindowFromPoint',
            'GetSystemMetrics','MonitorFromWindow','GetDpiForWindow','GetScaleFactorForMonitor','GetDCEx',
            'ReleaseDC','WindowFromDC','GetDCOrgEx','GetClipBox','BitBlt')
        $actualCalls=@([regex]::Matches($native,'\bextern\s+\w+\s+(\w+)\(') | ForEach-Object {$_.Groups[1].Value})
        if((Compare-Object $actualCalls $fixedCalls) -or [regex]::Matches($native,'DllImport\(').Count -ne $fixedCalls.Count -or
           ($native+$workerCode+$parent) -match 'OpenClient|BoundSite|AccessibleChildren|GingerDocumentSource|GingerGridSource|EntryPoint|NativeLibrary|LibraryImport|CopyFromScreen|PrintWindow|GetWindowDC|CreateDC|StretchBlt|\.Save\(|Start-Transcript|Out-File|Add-Content|Set-Content|Write-Host|Invoke-Expression|ginger-baseline-window' -or
           [regex]::Matches($native,'\bBitBlt\(').Count -ne 2 -or [regex]::Matches($native,'\bGetDCEx\(').Count -ne 2 -or
           $native -notmatch 'GetDCEx\(t.Handle, IntPtr.Zero, 0x1B\)' -or
           $native -notmatch '(?s)VerifySource\(t, dc\);\s*if \(!BitBlt\(dest, 0, 0, t.Width, t.Height, dc, 0, 0, 0x00CC0020\)\) throw Invalid\(\);\s*VerifySource\(t, dc\);' -or
           $workerCode -notmatch 'GingerTabImageSource\]::new\(\[GingerTabOcr\]::ReadPng,4096,\$deadline,15000\)' -or
           $workerCode -notmatch 'GingerObservationQuery.Run\("UNIXGT01", "UNIXGT02", 30, 4000000,'){
            throw 'The separate tab witness must be restricted to the three verified window surfaces'
        }
    }else{
        if(($native+$workerCode+$parent) -match 'accValue|accSelection|accSelect|accFocus|accDescription|GingerDocumentSource|AccessibleObjectFromWindow' -or
           [regex]::Matches($native,'\.get_accName\(').Count -ne 1 -or
           $native -notmatch '(?s)if \(Role\(cell, id\) != 25\) throw Invalid\(\);\s*string label = cell.get_accName\(id\);\s*if \(Role\(cell, id\) != 25' -or
           $native -notmatch 'result != 1 \|\| obtained != count' -or
           $native -notmatch 'i % 16 == 0\) reply.Checkpoint\(Sample\(i\)\)' -or
           $native -notmatch '(?s)reply.VerifyTarget\(table.ToInt64\(\)\);.*Rows\(client, target, reply\);'){
            throw 'Only structural roles, exact counts and verified header labels are allowed'
        }
    }
}
$sources=@(Get-ChildItem -LiteralPath $scripts -File | Where-Object Extension -in @('.ps1','.py','.cs'))+
    @(Get-ChildItem -LiteralPath $desktop -File -Filter '*.cs')
foreach($file in $sources){
    $code=[IO.File]::ReadAllText($file.FullName)
    if($file.Name -eq $launcher){
        # Pin fixed package paths only. The launcher cannot acquire or inspect
        # the controller's session lock, or use any other lease operation.
        $code=$code.Replace('GingerBaselineFileLock.PinPackageComponent(','')
    }
    if(($file.Name -ne $capture -and $code -match '\bGingerBaselineCapture\b') -or
       ($file.Name -notin @($view,$composed) -and $code -match '\bIGingerBaselineViewSource\b') -or
       ($file.Name -ne $composed -and $code -match '\bGingerBaselineViewSource\b') -or
       ($file.Name -notin @($view,$grid,$gridPacket,$composed) -and $code -match '\b(?:IGingerGridSource|GingerGridEvidence)\b') -or
       ($file.Name -notin @($view,$document,$composed) -and $code -match '\b(?:IGingerDocumentSource|GingerDocumentEvidence)\b') -or
       ($file.Name -notin @($view,$document,$gridPacket) -and $code -match '\bGingerBaselineView\b') -or
       ($file.Name -notin @($grid,$composed) -and $code -match '\bGingerBaselineGrid\b') -or
       ($file.Name -ne $grid -and $code -match '\bGingerGridRequest\b') -or
       ($file.Name -notin @($grid,$gridPacket) -and $code -match '\bGingerGridPacket\b') -or
       ($file.Name -notin @($document,$grid,$tabsReader,$observation) -and $code -match '\bGingerObservationRequest\b') -or
       ($file.Name -notin @($view,$tabsReader) -and $code -match '\bIGingerTabSource\b') -or
       ($file.Name -notin @($tabsReader,$composed) -and $code -match '\bGingerBaselineTabSource\b') -or
       ($file.Name -ne $tabsReader -and $code -match '\bGingerTabsRequest\b') -or
       ($file.Name -notin @($tabsReader,$tabsPacket) -and $code -match '\bGingerTabsPacket\b') -or
       ($file.Name -notin @($tabsHost,$tabsNative) -and $code -match '\b(?:GingerTabsSource|GingerTabsReply)\b') -or
       ($file.Name -notin @($launcher,$tabsHost) -and $code -match 'ginger-tabs-(?:host\.ps1|source\.cs)') -or
       ($file.Name -notin @($gridHost,$gridSource) -and $code -match '\b(?:GingerGridSource|GingerGridReply)\b') -or
       ($file.Name -notin @($launcher,$gridHost) -and $code -match 'ginger-grid-(?:host\.ps1|source\.cs)') -or
       ($file.Name -notin @($launcher,$documentHost,$gridHost,$tabsHost) -and $code -match 'ginger-evidence-(?:channel|windows)\.cs') -or
       ($file.Name -notin @($document,$composed) -and $code -match '\bGingerBaselineDocument\b') -or
       ($file.Name -ne $document -and $code -match '\bGingerDocumentRequest\b') -or
       ($file.Name -notin @($documentHost,$documentSource) -and $code -match '\b(?:GingerDocumentQuery|GingerDocumentSource|GingerDocumentReply)\b') -or
       ($file.Name -ne $documentHost -and $code -match '\bGingerDocumentWorker\b') -or
       ($file.Name -ne $launcher -and $code -match 'ginger-document-(?:host|source)\.cs|GingerDocument\.x(?:86|64)\.exe') -or
       $code -match 'ginger-document-host\.ps1' -or
       ($file.Name -notin @($view,$tabs,$tabsReader,$tabsPacket,$composed) -and $code -match '\b(?:GingerBaselineTabs|GingerTabEvidence)\b') -or
       ($file.Name -notin @($capture,$observer) -and $code -match '\bGingerBaselineObservation\b') -or
       ($file.Name -notin @($observer,$lease) -and $code -match '\b(?:IGingerBaselineProofs|GingerReadLifetime)\b') -or
       ($file.Name -notin @($lease,$fileLock) -and $code -match '\bGingerBaselineFileLock\b') -or
       ($file.Name -ne $lease -and
        $code -match '\b(?:GingerBaselineLease|GingerBaselineProofs|IGingerReadAuthority|GingerReadDecision)\b') -or
       ($file.Name -notin @($observer,$platform) -and
        ($code -match '\b(?:GingerBaselineObserver|GingerBaselineWindows)\b' -or
        ($file.Name -notin @($document,$grid,$tabsReader,$observation,$composed) -and $code -match '\bIGingerBaselinePlatform\b')))){
        throw "Unexpected live capture in $($file.Name)"
    }
    if($file.Name -eq $capture){
        $code=$code.Replace('GingerBaselineHost.RunAsync(','').Replace('new GingerBaselineRequest(','')
    }
    if($file.Name -eq $composed){
        $code=$code -replace '(?m)//.*$', ''
        if($code -match 'GingerDiagnostics|ReadAuthority|GingerProbeBudget|OpenView|Process|\.ps1|DllImport|LibraryImport|GingerBaselineHost|\.Run\(' -or
            [regex]::Matches($code,'new\(target, platform\)').Count -ne 3){
            throw 'The combined source must delegate to the three limited readers only'
        }
    }
    if($file.Name -eq $document){
        $code=$code.Replace('GingerBaselineHost.DocumentStartInfo(','').Replace('GingerBaselineHost.OpenDocumentPackage(','')
        $code=$code.Replace('GingerBaselineView.ValidateDocument(','')
        if($code -match '\bGingerBaselineView\b'){throw 'Field evidence cannot construct the complete view'}
    }
    if($file.Name -eq $grid){
        $code=$code.Replace('GingerBaselineHost.GridStartInfo(','').Replace('GingerBaselineHost.OpenGridPackage(','')
    }
    if($file.Name -eq $tabsReader){
        $code=$code.Replace('GingerBaselineHost.TabsStartInfo(','').Replace('GingerBaselineHost.OpenTabsPackage(','')
    }
    if($file.Name -eq $gridPacket){
        $code=$code.Replace('GingerBaselineView.CountRows(','')
        if($code -match '\bGingerBaselineView\b'){throw 'Table evidence cannot construct the complete view'}
    }
    if($file.Name -eq $launcher){
        foreach($helper in $bundle){$code=$code.Replace($helper,'')}
    }elseif($code -match 'ginger-baseline-host\.ps1|\bGingerBaselineHost\b'){
        throw "Unexpected baseline host activation in $($file.Name)"
    }
    if($file.Name -eq $hostScript){
        foreach($helper in $inputLibrary,$library,$readerLibrary){$code=$code.Replace($helper,'')}
    }
    if($file.Name -ne $readerLibrary -and ($code -match 'ginger-baseline-reader\.ps1' -or
       ($file.Name -ne $hostScript -and $code -match '\bInvoke-GingerBaselineRead\b'))){
        throw "Unexpected live baseline reader in $($file.Name)"
    }
    if($file.Name -ne $inputLibrary -and ($code -match 'ginger-baseline-input\.ps1|new\s+GingerBaselineRequest\b' -or
       ($file.Name -ne $readerLibrary -and $code -match '\bGingerBaselineInput\b'))){
        throw "Unexpected active baseline input in $($file.Name)"
    }
    if($file.Name -notin @($name,$library,$tabsHost) -and ($code -match 'ginger-(?:tab-ocr|baseline-window)\.ps1|\bGingerTabOcr\b' -or
       ($file.Name -ne $readerLibrary -and $code -match 'New-GingerBaselineTabSession'))){
        throw "Unexpected live reference to the baseline window or OCR in $($file.Name)"
    }
}
Write-Output 'PASS: static memory OCR boundaries, isolation and packaging'
