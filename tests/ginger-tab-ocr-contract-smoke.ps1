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
$operationPath=[IO.Path]::GetFullPath((Join-Path $desktop 'GingerBaselineOperation.cs'))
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
$gridHost='ginger-grid-host.cs'
$gridSource='ginger-grid-source.cs'
$tabsHost='ginger-tabs-host.cs'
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
# The compiled witness must use the same inert C# literals as the other
# readers. Inspect their syntax without evaluating any PowerShell.
function Get-TabLiteral([string]$file){
    $tokens=$null
    $errors=$null
    $tree=[Management.Automation.Language.Parser]::ParseFile($file,[ref]$tokens,[ref]$errors)
    $blocks=@($tree.FindAll({param($n)
        $n -is [Management.Automation.Language.StringConstantExpressionAst] -and
        $n.StringConstantType -eq 'SingleQuotedHereString'
    },$true))
    if($errors.Count -or $blocks.Count -ne 1 -or
       $blocks[0].Value -match 'DllImport|LibraryImport|GetWindowDC|CopyFromScreen|BitBlt|FileStream|\bFile\.|System\.Net|Console\.|Process\.Start'){
        throw 'Expected one in-memory C# tab adapter'
    }
    return ($blocks[0].Value -replace '\s+','')
}
$imaging=Get-TabLiteral (Join-Path $scripts 'ginger-tab-imaging.ps1')
$realOcr=Get-TabLiteral $path
$fakeOcr=Get-TabLiteral (Join-Path $PSScriptRoot 'GingerDiagnostics.Smoke/fixtures/ginger-tab-ocr.ps1')
if(!$imaging.Contains('ReadBoundPixels=ConvertBound;ReadLabel=Recognize;') -or
   !$imaging.Contains('if(++labels>3)') -or !$imaging.Contains('cancellation.CancelAfter(Remaining(true))') -or
   !$imaging.Contains('using(varstream=newSystem.IO.MemoryStream()){label.Save(stream,ImageFormat.Png);') -or
   [regex]::Matches($imaging,'\.Save\(').Count -ne 1 -or
   !$realOcr.Contains('OcrEngine.TryCreateFromUserProfileLanguages()') -or
   !$fakeOcr.Contains('ReadPng=Decode;') -or $fakeOcr -match 'Windows\.|OcrEngine|WinRT|Accessibility'){
    throw 'Tab preparation, recognition budget or OCR isolation changed'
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
            if($item -match '(?:^|/)ginger-(?:(?:document-source|grid-source|tabs-source|evidence-windows)\.cs|tab-ocr\.ps1)$'){$item}
        }
    })
    if((Compare-Object @("$prefix$documentSource","$prefix$gridSource","$prefix$tabsNative",
            "$prefix$evidenceWindows","$prefix$name") $bindings -CaseSensitive)){
        throw 'Observation packages must use only the providers for their own build'
    }
}
[xml]$props=[IO.File]::ReadAllText((Join-Path $desktop 'GingerBaselineHost.props'))
$readerBuild=$props.SelectSingleNode('/Project/Target[@Name="BuildGingerObservationReaders"]')
$image='$(_ReaderOut)Ginger%(_ReaderTarget.Kind).%(_ReaderTarget.Identity).exe'
$readerSources='@(_ReaderCommon);$(_ReaderRoot)ginger-%(_ReaderTarget.Stem)-host.cs;$(_ReaderProvider)ginger-%(_ReaderTarget.Stem)-source.cs;%(_ReaderTarget.TabCode)'
if(!$readerBuild -or $readerBuild.SelectNodes('Csc').Count -ne 1 -or
   $readerBuild.Csc.Sources -cne $readerSources -or $readerBuild.Csc.References -cne '@(_ReaderReference);%(_ReaderTarget.TabReferences)' -or
   $readerBuild.Csc.MainEntryPoint -cne 'Ginger%(_ReaderTarget.Kind)Worker' -or $readerBuild.Csc.TargetType -cne 'exe' -or
   $readerBuild.Csc.Platform -cne '%(_ReaderTarget.Identity)' -or
   $readerBuild.Csc.NoConfig -ne 'true' -or $readerBuild.Csc.NoStandardLib -ne 'true' -or
   $readerBuild.Csc.Deterministic -ne 'true' -or $readerBuild.Csc.OutputAssembly -cne $image){
    throw 'Each precompiled reader must have a fixed source, entry point and output'
}
# The build may extract two literals, never import an adapter or run OCR.
$extractor=$props.SelectSingleNode('/Project/UsingTask[@TaskName="ExtractGingerTabCode"]')
$extract=@($readerBuild.SelectNodes('ExtractGingerTabCode'))
if(!$extractor -or $extractor.TaskFactory -cne 'RoslynCodeTaskFactory' -or
   $extractor.AssemblyFile -cne '$(MSBuildToolsPath)\Microsoft.Build.Tasks.Core.dll' -or
   $extract.Count -ne 2 -or $readerBuild.SelectNodes('Exec').Count -ne 0 -or
   $extract[0].Script -cne '$(_ReaderRoot)ginger-tab-imaging.ps1' -or $extract[0].Destination -cne '$(_ReaderOut)Imaging.cs' -or
   $extract[1].Script -cne '$(_ReaderProvider)ginger-tab-ocr.ps1' -or $extract[1].Destination -cne '$(_ReaderOut)Ocr.cs'){
    throw 'Only the fixed tab processor and project-specific recognizer may supply compiled tab code'
}
$extractCode=$extractor.SelectSingleNode('Task/Code').InnerText -replace '\s+',''
if(!$extractCode.Contains('File.ReadAllText(Script,utf8)') -or
   !$extractCode.Contains('text.LastIndexOf("@''\n",StringComparison.Ordinal)!=start') -or
   !$extractCode.Contains('text.LastIndexOf("\n''@",StringComparison.Ordinal)!=end') -or
   !$extractCode.Contains('File.WriteAllText(Destination,text.Substring(start+3,end-start-3),utf8);') -or
   $extractCode -match 'PowerShell|Process\.|Assembly\.|ScriptBlock|WebClient|HttpClient|Invoke\('){
    throw 'Tab source extraction must copy exactly one literal block without execution'
}
# Pin every CPU to its own provider and entry point. Production and test
# projects share the channel but must never compile the same platform.
$inputs=@(foreach($node in $props.SelectNodes('//_ReaderProvider|//_ReaderTarget|//_ReaderReference|//_ReaderCommon|//_TabCode|//_TabReference')){
    $condition=$node.GetAttribute('Condition').Replace("'","") -replace '\s+',''
    if($node.LocalName -eq '_ReaderProvider'){
        '_ReaderProvider|'+$condition+'|'+$node.InnerText.Replace('\','/')
        continue
    }
    foreach($item in $node.GetAttribute('Include').Replace('\','/').Split(';')){
        $binding=$node.LocalName+'|'+$condition+'|'+$item
        if($node.LocalName -eq '_ReaderTarget'){
            $binding+='|'+$node.Kind+'|'+$node.Stem
            if($node.Kind -eq 'Tabs'){
                if($node.TabCode -cne '@(_TabCode)' -or $node.TabReferences -cne '@(_TabReference)'){
                    throw 'Missing fixed tab encoding and OCR inputs'
                }
            }elseif($node.HasAttribute('TabCode') -or $node.HasAttribute('TabReferences')){
                throw 'Document and grid readers must not compile OCR code'
            }
        }
        $binding
    }
})
$expected=@(
    '_ReaderProvider|$(MSBuildProjectName)==BabyAI.Desktop|$(_ReaderRoot)',
    '_ReaderProvider|$(MSBuildProjectName)==GingerDiagnostics.Smoke|fixtures/',
    '_ReaderTarget||x86|Document|document','_ReaderTarget||x64|Document|document',
    '_ReaderTarget||x86|Grid|grid','_ReaderTarget||x64|Grid|grid',
    '_ReaderTarget||x86|Tabs|tabs','_ReaderTarget||x64|Tabs|tabs',
    '_TabCode||$(_ReaderOut)Imaging.cs','_TabCode||$(_ReaderOut)Ocr.cs',
    '_TabReference||$(_ReaderFramework)System.Drawing.dll',
    '_ReaderCommon||$(_ReaderRoot)ginger-evidence-channel.cs','_ReaderCommon||$(_ReaderProvider)ginger-evidence-windows.cs',
    '_ReaderReference||$(_ReaderFramework)mscorlib.dll','_ReaderReference||$(_ReaderFramework)System.dll',
    '_ReaderReference||$(_ReaderFramework)System.Core.dll',
    '_ReaderReference|$(MSBuildProjectName)==BabyAI.Desktop|$(_ReaderFramework)Accessibility.dll'
)
foreach($assembly in 'Collections','IO','Runtime','Threading','Threading.Tasks','Runtime.WindowsRuntime','Runtime.InteropServices.WindowsRuntime'){
    $expected+='_TabReference|$(MSBuildProjectName)==BabyAI.Desktop|$(_ReaderFramework)System.'+$assembly+'.dll'
}
foreach($contract in 'Foundation','Storage','Graphics','Media','Globalization'){
    $expected+='_TabReference|$(MSBuildProjectName)==BabyAI.Desktop|$(_WinMetadata)Windows.'+$contract+'.winmd'
}
if(Compare-Object $expected $inputs -CaseSensitive){throw 'Unexpected reader source, CPU or dependency'}
$resource=$readerBuild.SelectSingleNode('ItemGroup/EmbeddedResource[@Include="@(_ReaderArtifact)"]')
$content=$readerBuild.SelectSingleNode('ItemGroup/Content[@Include="@(_ReaderArtifact)"]')
$artifact=$readerBuild.SelectSingleNode('ItemGroup/_ReaderArtifact')
if(!$resource -or !$content -or !$artifact -or
   $artifact.Include -cne ($image+';'+$image+'.config') -or $artifact.Kind -cne '%(_ReaderTarget.Kind)' -or
   $resource.LogicalName -cne 'UNIX.Ginger.%(_ReaderArtifact.Kind).%(Filename)%(Extension)' -or
   $content.Link -cne 'Ginger\%(_ReaderArtifact.Kind)\%(Filename)%(Extension)' -or
   $content.CopyToOutputDirectory -cne 'Always' -or $content.CopyToPublishDirectory -cne 'Always' -or
   $readerBuild.Copy.SourceFiles -cne '$(_ReaderRoot)ginger-observation.config' -or
   $readerBuild.Copy.DestinationFiles -cne ($image+'.config')){
    throw 'Each reader and its runtime configuration must be bound to separate embedded copies'
}
$config=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-observation.config'))
if($config -notmatch '<loadFromRemoteSources enabled="false"\s*/>' -or
   $config -match 'assemblyBinding|codeBase|probing|appDomainManager|configSource|<!DOCTYPE'){
    throw 'Unexpected observation reader dependency redirection'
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
$rpcThrows=0
foreach($method in $methods){
    if($method.Static -and
       $method.Extent.Text -ceq "[Runtime.InteropServices.COMException]::new('Ginger baseline read failed',0x80010100)"){
        $parent=$method.Parent
        while($parent -is [Management.Automation.Language.CommandExpressionAst] -or
              $parent -is [Management.Automation.Language.PipelineAst]){$parent=$parent.Parent}
        if($parent -isnot [Management.Automation.Language.ThrowStatementAst]){throw 'Unexpected numeric refusal'}
        $rpcThrows++
        continue
    }
    if($method.Member -isnot [Management.Automation.Language.StringConstantExpressionAst] -or
       $method.Member.Value -notin $allowedMethods){
        throw 'Unexpected method or dynamic invocation in baseline reader'
    }
}
if($rpcThrows -ne 1){throw 'Expected one fixed numeric refusal without an inner exception'}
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
# The coordinator may compose the isolated readers, but nothing in the
# application, packaging or scripts may activate the coordinator itself.
function Test-OperationIsolation([string]$folder){
    foreach($item in Get-ChildItem -LiteralPath $folder -Force){
        if($item.PSIsContainer){
            if($item.Name -notin @('bin','obj','__pycache__') -and
               !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
                Test-OperationIsolation $item.FullName
            }
        }elseif($item.FullName -cne $operationPath -and
                $item.Extension -in @('.cs','.csproj','.props','.targets','.xaml','.ps1','.psm1','.py','.js','.mjs','.cmd','.bat') -and
                [IO.File]::ReadAllText($item.FullName) -match 'GingerBaselineOperation'){
            throw "Unexpected reference to the isolated read operation in $($item.Name)"
        }
    }
}
foreach($folder in 'desktop','scripts','installer'){
    Test-OperationIsolation (Join-Path $PSScriptRoot "../$folder")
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
$imageSource=[IO.File]::ReadAllText((Join-Path $desktop 'GingerProcessImage.cs'))
if(($observerSource+$imageSource) -match 'DllImport|LibraryImport|GingerBaselineWindows|GingerBaselineRequest|GingerBaselineStore' -or
   ($observerSource+$platformSource+$imageSource) -match 'SendMessage|PostMessage|SendInput|SetForeground|ReadProcessMemory|GetDC\(|GingerDesktopSession|ProcessStartInfo|\.ps1\b|GingerDiagnostics\.'){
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
# Native metadata is compiled but never queried by this test. Only storage can
# be reused. The image and counter still belong to one freshly checked PID.
$nativeProcess=($platformSource -replace '(?m)^\s*//.*$','') -replace '\s+',''
$signature='[DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]'+
    'privatestaticexternboolQueryFullProcessImageNameW(SafeProcessHandlehandle,uintflags,[Out]char[]name,refintlength);'
if(!$nativeProcess.Contains($signature) -or [regex]::Matches($nativeProcess,'QueryFullProcessImageNameW').Count -ne 2){
    throw 'Expected a single Unicode image query with an output buffer'
}
$offset=0
foreach($part in @(
    'LiveProcess(handle,pid,outlongcreation)',
    'IsWow64Process(handle,outboolwow64)',
    'GingerProcessImage.Read(handle,QueryFullProcessImageNameW,ArrayPool<char>.Shared);if(nameisnull)returnnull;',
    'boolis32Bit=!Environment.Is64BitOperatingSystem||wow64;',
    'if(is32Bit)',
    'usingvartarget=Process.GetProcessById(pid);budget.Remaining();virtualBytes=target.VirtualMemorySize64;',
    'if(!LiveProcess(handle,pid,outlongafter)||after!=creation)returnnull;')){
    $offset=$nativeProcess.IndexOf($part,$offset,[StringComparison]::Ordinal)
    if($offset -lt 0){throw 'Image and memory checks must use a fresh bracketed sample'}
    $offset+=$part.Length
}
$leaseSource=[IO.File]::ReadAllText((Join-Path $desktop $lease))
$lockSource=[IO.File]::ReadAllText((Join-Path $desktop $fileLock))
# A blocked main reader must observe the same expiry and revocation as the
# independent probes. The final budget check follows verified readback.
foreach($contract in @(
    @{Source=$captureSource; Required=@(
        'varbudget=newGingerProbeBudget(timeout,stop.Token);',
        'TimeSpanRemaining()=>budget.Remaining();',
        'varstate=inspect(budget);',
        'budget.Revoked.UnsafeRegister(_=>{budget.Report(GingerReadFailure.PermissionRevoked);stop.Cancel();},null)',
        'newGingerBaselineRequest(session,root,expected,budget.DeadlineUtcTicks)',
        'usingvartimer=processCurrentisnull?null:newPeriodicTimer(TimeSpan.FromMilliseconds(500));',
        'varwatch=timerisnull?Task.CompletedTask:WatchProcessAsync(timer,processCurrent!);try{returnawaitGingerBaselineHost.RunAsync(request,use32Bit,Remaining(),stop.Token)',
        'while(awaittimer.WaitForNextTickAsync().ConfigureAwait(false)){Remaining();if(!current(budget))thrownewInvalidDataException();}}catch{stop.Cancel();throw;}',
        'finally{timer?.Dispose();awaitwatch.ConfigureAwait(false);}',
        'usingvartimer=newPeriodicTimer(TimeSpan.FromMilliseconds(100));varwatch=WatchAsync(store,timer);',
        'store.CheckReadingAllowed();Remaining();returnresult;',
        'finally{revocation.Dispose();}')},
    @{Source=$leaseSource; Required=@(
        'authority=bind(Id)??throw',
        'decision.LeaseId!=Id||decision.OperationId!=operation',
        'decision.Revoked!=lifetime.Revoked||decision.ExpiresUtc!=lifetime.Expires',
        'return!stopped&&!checking&&!viewAvailable&&lifetimeisnotnull&&budget.Bind(lifetime);')},
    @{Source=$observerSource; Required=@(
        'Revoked=>Volatile.Read(reflifetime)?.Revoked??default;',
        'DeadlineUtcTicks=>Math.Min(deadline,Volatile.Read(reflifetime)?.Expires.UtcTicks??long.MaxValue);',
        'Interlocked.CompareExchange(reflifetime,owner,null)',
        'left=Math.Min(left,owner.RemainingTicks);')}
)){
    $body=($contract.Source -replace '(?m)^\s*//.*$','') -replace '\s+',''
    foreach($binding in $contract.Required){
        if([regex]::Matches($body,[regex]::Escape($binding)).Count -ne 1){
            throw "Missing or duplicated read lifetime binding: $binding"
        }
    }
}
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
   ($channelCode+$nativePlatform) -match 'get_acc|AccessibleChildren|GingerGridSource|GingerDocumentSource|GingerTabsSource|GingerTabOcr'){
    throw 'The shared code may not read control contents or activate a provider'
}
$parts=@{
    document=@{ Kind='Document'; Wire='"UNIXGD01","UNIXGD02",15,12288' }
    grid=@{ Kind='Grid'; Wire='"UNIXGG01","UNIXGG02",60,699148' }
    tabs=@{ Kind='Tabs'; Wire='"UNIXGT01","UNIXGT02",30,4000000' }
}
foreach($part in 'document','grid','tabs'){
    $provider="ginger-$part-source.cs"
    $workerCode=[IO.File]::ReadAllText((Join-Path $scripts "ginger-$part-host.cs"))
    $native=[IO.File]::ReadAllText((Join-Path $scripts $provider))
    $readerFile=if($part -eq 'grid'){$grid}elseif($part -eq 'tabs'){$tabsReader}else{$document}
    $parent=[IO.File]::ReadAllText((Join-Path $desktop $readerFile))
    if(($channelCode+$nativePlatform+$parentChannel+$workerCode+$native+$parent) -match 'GingerBaselineRequest|GingerBaselineStore|GingerBaselineCapture|GingerDesktopSession|ginger-navigation|GetEnvironmentVariable|\$env:|SendInput|SendKeys|SendMessage|SetForegroundWindow|accDoDefaultAction|put_accValue|GetDC\(|GetWindowText|Read-GingerBaselinePacket|HttpClient|WebClient|File\.Write|WriteAllText|Process\.Start\('){
        throw 'An observation worker must remain separate from navigation, row data and writes'
    }
    $kind=$parts[$part].Kind
    $wire=$parts[$part].Wire
    $entryCode=($workerCode -replace '(?m)//.*$', '') -replace '\s+',''
    $entryGuard='if(args.Length!=0||!Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected)'+
        'thrownewInvalidDataException();Ginger'+$kind+'Reply.Run();return0;'
    if((Test-Path -LiteralPath (Join-Path $scripts "ginger-$part-host.ps1")) -or
       !$entryCode.Contains('[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.System32)]') -or
       !$entryCode.Contains('staticclassGinger'+$kind+'Worker{') -or
       $entryCode -notmatch '\[STAThread\]publicstaticintMain\(string\[\]args\)' -or
       [regex]::Matches($entryCode,'Main\(').Count -ne 1 -or
       !$entryCode.Contains($entryGuard) -or
       [regex]::Matches($entryCode,'Console\.OpenStandardError\(').Count -ne 1 -or
       [regex]::Matches($entryCode,'Ginger\w+Reply\.Run\(\);').Count -ne 1 -or
       [regex]::Matches($entryCode,'GingerObservationQuery\.Run\(').Count -ne 1 -or
       !$entryCode.Contains('GingerObservationQuery.Run('+$wire+',') -or
       $workerCode -match 'DllImport\(|LibraryImport\(' -or
       ($native+$workerCode) -match 'OpenStandardInput|OpenStandardOutput|Console\.(?:In|Out|Write|Read)|(?:Assembly|NativeLibrary)\.Load|LibraryImport\(|ProcessStartInfo|File\.Read|\.ps1\b' -or
       ($part -ne 'tabs' -and ($native+$workerCode) -match 'GingerTabsSource|GingerTabOcr|GingerTabImageSource')){
        throw "Unexpected compiled $part witness entry point or wire protocol"
    }
    if($part -eq 'document'){
        if($native -match 'DllImport\(' -or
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
           [regex]::Matches($entryCode,'newGingerTabsSource\(q\)').Count -ne 1 -or
           [regex]::Matches($entryCode,'source\.Read\(reply\);').Count -ne 1 -or
           [regex]::Matches($entryCode,'newGingerTabImageSource\(GingerTabOcr\.ReadPng,4096,q\.DeadlineUtcTicks,15000\)').Count -ne 1 -or
           !$entryCode.Contains('convert=images.ReadBoundPixels;identify=images.ReadLabel;') -or
           !$entryCode.Contains('sets==2&&frames==6&&sample.Index==2') -or
           !$entryCode.Contains('first[index][i]==rgb[i]') -or
           !$entryCode.Contains('Math.Min(15L*TimeSpan.TicksPerSecond,query.DeadlineUtcTicks-DateTime.UtcNow.Ticks)')){
            throw 'The separate tab witness must be restricted to the three verified window surfaces'
        }
    }else{
        if(($native+$workerCode+$parent) -match 'accValue|accSelection|accSelect|accFocus|accDescription|GingerDocumentSource|AccessibleObjectFromWindow' -or
           [regex]::Matches($native,'DllImport\(').Count -ne 1 -or
           $native -notmatch 'DllImport\("oleacc\.dll"\)\]\s*private static extern int AccessibleChildren\(' -or
           [regex]::Matches($entryCode,'newGingerGridSource\(q\)').Count -ne 1 -or
           [regex]::Matches($entryCode,'source\.Read\(reply\);').Count -ne 1 -or
           !$entryCode.Contains('privateconstintBodyLimit=512*1024;') -or
           [regex]::Matches($native,'\.get_accName\(').Count -ne 1 -or
           $native -notmatch '(?s)if \(Role\(cell, id\) != 25\) throw Invalid\(\);\s*string label = cell.get_accName\(id\);\s*if \(Role\(cell, id\) != 25' -or
           $native -notmatch 'result != 1 \|\| obtained != count \|\| slots\[count\] != null' -or
           $native -notmatch 'count > 503 \|\| slots\.Length != count \+ 1' -or
           $native -notmatch 'header && \+\+rows > 500' -or
           $native -notmatch 'i % 16 == 0\) reply.Checkpoint\(Sample\(i\)\)' -or
           $native -notmatch '(?s)reply.VerifyTarget\(table.ToInt64\(\)\);.*Rows\(client, target, reply\);'){
            throw 'Only structural roles, exact counts and verified header labels are allowed'
        }
    }
}
$sources=@(Get-ChildItem -LiteralPath $scripts -File | Where-Object Extension -in @('.ps1','.py','.cs'))+
    @(Get-ChildItem -LiteralPath $desktop -File -Filter '*.cs')
if(@($sources | Where-Object FullName -ceq $operationPath).Count -ne 1){throw 'Missing isolated read operation'}
foreach($file in $sources){
    $code=[IO.File]::ReadAllText($file.FullName)
    if($file.FullName -ceq [IO.Path]::GetFullPath((Join-Path $desktop 'GingerDiagnostics.cs'))){
        # A marker exception is not a request. Only the verified, silent
        # primary reader can signal it, after checking the remaining budget.
        $transport=($code -replace '(?m)^\s*//.*$','') -replace '\s+',''
        foreach($part in @(
            'verifiedMain:packageisnotnull&&requestisGingerBaselineRequest',
            'if(verifiedMain&&process.ExitCode==GingerBaselineRequest.RpcExit&&(awaitstdout).Length==0&&(awaitstderr).Length==0){request!.Remaining();thrownewGingerBaselineRequest.RpcRefusal();}',
            'newGingerBaselineRequest.RpcRefusal(')){
            if([regex]::Matches($transport,[regex]::Escape($part)).Count -ne 1){
                throw 'Unexpected reader refusal protocol'
            }
        }
        $code=$code.Replace('throw new GingerBaselineRequest.RpcRefusal();','')
    }
    if($file.FullName -ceq $operationPath){
        # Limit the coordinator to the verified composition. Count calls
        # independently of local variable names or the layout of its source.
        $code=$code -replace '(?m)^\s*//.*$',''
        # Exempt exactly one fail-closed sample. No catch or other provider call
        # is allowed anywhere else in the coordinator.
        $compact=$code -replace '\s+',''
        $guard='boolProcessCurrent(GingerProbeBudgetbudget){GingerProcessSample?sample;try{sample=platform.ProcessSample(target.ProcessId,budget);}catch{sample=null;}budget.Remaining();returnsampleisnotnull&&sample.Matches(target,budget);}'
        if([regex]::Matches($compact,[regex]::Escape($guard)).Count -ne 1 -or
           [regex]::Matches($compact,'ProcessCurrent').Count -ne 2 -or
           [regex]::Matches($compact,'catch').Count -ne 1 -or
           !$compact.Contains('newGingerBaselineCapture(root,expected,use32Bit,Inspect,ProcessCurrent);')){
            throw 'The isolated host must use only the bounded process sample for the original target'
        }
        $code=$code -creplace 'catch\s*{\s*sample\s*=\s*null;\s*}', ''
        $allowed=@('GingerBaselineOperation','RunAsync','RunAsync','Exchange','InvalidDataException',
            'Inspect','GingerObservedTarget','Acquire','GingerBaselineView','GingerBaselineViewSource',
            'GingerBaselineObserver','GingerBaselineProofs','Inspect','Remaining','BindCapture',
            'ProcessCurrent','ProcessSample','Remaining','Matches',
            'GingerBaselineCapture','ConfigureAwait','Dispose')
        $calls=@([regex]::Matches($code,'\b(\w+)\s*\(') | ForEach-Object {$_.Groups[1].Value} |
            Where-Object {$_ -cnotin @('if','return')})
        if((Compare-Object $allowed $calls -CaseSensitive) -or
           $code -match 'GingerBaselineWindows|GingerReadDecision|\b(?:catch|extern|unsafe|dynamic|while|for|foreach|goto)\b|\[|#|\.ps1\b' -or
           $code -notmatch 'Interlocked\.Exchange\(ref attempted, 1\) != 0' -or
           $code -notmatch 'GingerBaselineLease\.Acquire\(lockDirectory, operation, target, bind, budget\)' -or
           $code -notmatch 'observer!\.Inspect\(budget\.Remaining\(\), budget\.Token, budget\)' -or
           $code -notmatch 'result is not null && lease\.BindCapture\(budget\)' -or
           $code -notmatch '(?s)return await capture\.RunAsync\(timeout, token\)\.ConfigureAwait\(false\);\s*}\s*finally\s*{\s*lease\?\.Dispose\(\);'){
            throw 'Unexpected call, fallback or live dependency in isolated read operation'
        }
        # Exempt only the required internal types, then apply every other
        # host, script and native access restriction to this file as well.
        $code=$code -creplace '\b(?:GingerBaseline(?:Capture|ViewSource|View|Observation|Lease|Proofs|Observer)|IGingerReadAuthority|IGingerBaselinePlatform)\b',''
    }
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
       ($file.Name -ne $tabsHost -and $code -match '\bGingerTabsWorker\b') -or
       ($file.Name -ne $launcher -and $code -match 'ginger-tabs-(?:host|source)\.cs|GingerTabs\.x(?:86|64)\.exe') -or
       ($file.Name -notin @($gridHost,$gridSource) -and $code -match '\b(?:GingerGridSource|GingerGridReply)\b') -or
       ($file.Name -ne $gridHost -and $code -match '\bGingerGridWorker\b') -or
       ($file.Name -ne $launcher -and $code -match 'ginger-grid-(?:host|source)\.cs|GingerGrid\.x(?:86|64)\.exe') -or
       ($file.Name -notin @($launcher,$documentHost,$gridHost,$tabsHost) -and $code -match 'ginger-evidence-(?:channel|windows)\.cs') -or
       ($file.Name -notin @($document,$composed) -and $code -match '\bGingerBaselineDocument\b') -or
       ($file.Name -ne $document -and $code -match '\bGingerDocumentRequest\b') -or
       ($file.Name -notin @($documentHost,$documentSource) -and $code -match '\b(?:GingerDocumentQuery|GingerDocumentSource|GingerDocumentReply)\b') -or
       ($file.Name -ne $documentHost -and $code -match '\bGingerDocumentWorker\b') -or
       ($file.Name -ne $launcher -and $code -match 'ginger-document-(?:host|source)\.cs|GingerDocument\.x(?:86|64)\.exe') -or
       $code -match 'ginger-(?:document|grid|tabs)-host\.ps1' -or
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
