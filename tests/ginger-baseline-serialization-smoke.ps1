# Called by ginger-product-row-read-smoke.ps1 with its synthetic Fixture type.
# Keep all three legacy payloads in memory. No real driver or journal is loaded.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

function ConvertTo-FixtureBaselineJson($Rows,$Source) {
    $payload=[ordered]@{
        before=[ordered]@{process_id=5;rows=@($Rows)}
        baseline=[ordered]@{process_id=5;directory='fixture';source=$Source;row_count=$Rows.Length}
        bounds=[ordered]@{processId=5;tableHandle=$Source.TableHandle;folder='fixture';total=$Rows.Length;initialPosition=$Source.ObservedRowPosition}
    }
    ConvertTo-Json -InputObject $payload -Depth 10 -Compress
}

foreach($case in @('first','last','wide')) {
    $count=if($case -eq 'wide'){500}else{2}
    $position=if($case -eq 'last'){2}else{1}
    if($count -eq 500){[Fixture]::SetUpWideTable()}else{[Fixture]::SetUpSelection($position -eq 2)}
    $old=[Fixture]::ReadProductRows([IntPtr]1,[uint32]5)
    $selected=@($old | Where-Object Selected)
    if($old.Length -ne $count -or $selected.Count -ne 1 -or $selected[0].Observation.ObservedRowPosition -ne $position){
        throw 'Invalid reference selection in the synthetic table'
    }
    $expected=ConvertTo-FixtureBaselineJson $old $selected[0].Observation

    if($count -eq 500){[Fixture]::SetUpWideTable()}else{[Fixture]::SetUpSelection($position -eq 2)}
    $snapshot=[Fixture]::ReadProductBaseline([IntPtr]1,[uint32]5,'1','S',$count,[Func[string,object[]]]{param($stage) return $true})
    if($snapshot.CanWrite -isnot [bool] -or $snapshot.CanWrite -or $snapshot.CanMatch -isnot [bool] -or $snapshot.CanMatch){
        throw 'Baseline granted or omitted an input permission flag'
    }
    $actual=ConvertTo-FixtureBaselineJson $snapshot.Rows $snapshot.Source
    if(![string]::Equals($actual,$expected,[StringComparison]::Ordinal)){
        throw 'Baseline changed the order, contents or selection of a serialized payload'
    }
    if($actual -match '"Target"\s*:' -or $actual -match '"Can(?:Match|Write)"\s*:\s*true'){
        throw 'Serialized baseline exposed a live cell or granted input'
    }
    $decoded=ConvertFrom-Json -InputObject $actual
    if($decoded.before.rows.Count -ne $count -or $decoded.baseline.row_count -ne $count -or
       $decoded.bounds.total -ne $count -or $decoded.bounds.initialPosition -ne $position -or
       $decoded.bounds.tableHandle -ne 2 -or $decoded.baseline.source.ObservedRowPosition -ne $position){
        throw 'Serialized baseline did not identify the expected synthetic table and position'
    }
    for($i=0;$i -lt $count;$i++){
        $item=$decoded.before.rows[$i]
        if($item.Observation.ObservedRowPosition -ne ($i+1) -or $item.Selected -isnot [bool] -or
           $item.Selected -ne ($position -eq ($i+1)) -or $item.Observation.CanMatch){
            throw 'Unexpected row order, selection or match permission in baseline'
        }
        if($count -eq 500 -and ($item.Observation.Title -cne "item-$($i+1)" -or
            $item.Observation.PriceText -cne "price-$($i+1)" -or $item.Observation.LinkedProductText -cne "link-$($i+1)")){
            throw 'Synthetic fields swapped or truncated in baseline'
        }
    }
}

foreach($veto in @('final','text','empty','integer','multiple','exception')){
    [Fixture]::SetUpSelection($false)
    $stages=[Collections.Generic.List[string]]::new()
    $result=$null
    $failed=$false
    try {
        $result=[Fixture]::ReadProductBaseline([IntPtr]1,[uint32]5,'1','S',2,[Func[string,object[]]]{
            param($stage)
            $stages.Add($stage)
            switch($veto){
                'final' {return $stage -cne 'baseline_check'}
                'text' {return 'false'}
                'empty' {return $null}
                'integer' {return 1}
                'multiple' {'unexpected output';return $false}
                'exception' {throw 'Synthetic stop'}
            }
        })
    } catch { $failed=$true }
    if(!$failed -or $null -ne $result -or !$stages.Count){throw "Guard did not stop the baseline: $veto"}
    if($veto -eq 'final'){
        if($stages[$stages.Count-1] -cne 'baseline_check'){throw 'Final guard never ran'}
    }elseif($stages.Count -ne 1 -or [Fixture]::valuesRead -ne 0){
        throw "Ambiguous guard reached the table: $veto"
    }
}
'PASS: in-memory before, baseline and bounds agree on three selections; six unsafe session results rejected'
