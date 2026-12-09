$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$module=Import-Module (Join-Path $PSScriptRoot '..\scripts\RobotStudioApi.psm1') -Force -PassThru
$root=Join-Path ([IO.Path]::GetTempPath()) ('rs-client-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
try {
    $json="{`n  `"stationId`":`"test`", `"name`":`"Part ✓`"`n}"
    $id='00112233445566778899aabbccddeeff'
    $path=New-RsApiIntent -Directory $root -Route '/api/objects/place' -Json $json -RequestId $id
    $intent=Get-Content -Raw -LiteralPath $path|ConvertFrom-Json
    if($intent.body -cne $json -or $intent.requestId -cne $id){throw 'Intent changed exact JSON'}
    $rejected=$false
    try {New-RsApiIntent -Directory $root -Route '/api/objects/place' -Json $json -RequestId $id|Out-Null} catch {$rejected=$true}
    if(!$rejected){throw 'Intent overwritten'}
    $bodyId=[guid]::NewGuid().ToString('N')
    $bodyPath=New-RsApiIntent -Directory $root -Route '/api/robots' -Json ('{"requestId":"'+$bodyId+'"}')
    if([IO.Path]::GetFileName($bodyPath) -cne ($bodyId+'.intent.json')){throw 'Body ID not retained'}
    $rejected=$false
    try {New-RsApiIntent -Directory $root -Route '/api/robots' -Json ('{"requestId":"'+$bodyId+'"}') -RequestId $id|Out-Null} catch {$rejected=$true}
    if(!$rejected){throw 'Mismatched ID accepted'}
    & $module {
        $script:calls=[Collections.Generic.List[object]]::new()
        $script:mode='done'; $script:polls=0
        function script:Invoke-RsHttp {
            param($Method,$Route,$Body,$RequestId,$TokenPath,$TimeoutSec)
            $script:calls.Add(@{method=$Method;route=$Route;body=$Body;id=$RequestId})
            if($script:mode -eq 'transport'){throw 'Simulated lost response'}
            if($script:mode -eq 'lost-post' -and $Method -eq 'POST'){throw 'Simulated accepted POST with lost response'}
            $id='00112233445566778899aabbccddeeff'
            if($Method -eq 'POST'){return @{status=202;value=@{jobId=$id}}}
            if($Route.EndsWith('/state')){return @{status=200;value=@{activeStationMatches=$true}}}
            $script:polls++
            $state=if($script:mode -eq 'failed'){'failed'} elseif($script:polls -eq 1){'running'} else {'done'}
            return @{status=200;value=@{jobId=$id;status=$state;outcomeUncertain=($state -eq 'failed');result=@{ok=$true}}}
        }
    }
    $receipt=Invoke-RsApiIntent -IntentPath $path -TimeoutSec 5
    $calls=& $module {$script:calls.ToArray()}
    $posts=@($calls|Where-Object method -EQ POST)
    if($posts.Count -ne 1 -or $posts[0].body -cne $json -or $posts[0].id -cne $id -or $receipt.Job.status -ne 'done' -or !(Test-Path $receipt.ReceiptPath)){throw 'POST/poll contract failed'}
    & $module {$script:calls.Clear(); $script:mode='failed'}
    $receipt=Receive-RsApiJob -IntentPath $path
    $calls=& $module {$script:calls.ToArray()}
    if(@($calls|Where-Object method -EQ POST).Count -ne 0 -or !$receipt.StateAvailable -or !$receipt.Job.outcomeUncertain -or @($calls|Where-Object route -EQ ('/api/jobs/'+$id+'/state')).Count -ne 1){throw 'Uncertain outcome not reconciled by same-ID GET'}
    & $module {$script:calls.Clear(); $script:mode='transport'}
    $rejected=$false
    try {Invoke-RsApiIntent -IntentPath $path|Out-Null} catch {$rejected=$true}
    $calls=& $module {$script:calls.ToArray()}
    if(!$rejected -or @($calls|Where-Object method -EQ POST).Count -ne 1){throw 'Transport failure retried POST'}
    & $module {$script:calls.Clear(); $script:mode='lost-post'; $script:polls=0}
    $receipt=Invoke-RsApiIntent -IntentPath $path -TimeoutSec 5
    $calls=& $module {$script:calls.ToArray()}
    if(@($calls|Where-Object method -EQ POST).Count -ne 1 -or @($calls|Where-Object method -EQ GET).Count -lt 1 -or $receipt.Job.status -ne 'done'){throw 'Lost POST response not recovered by GET'}
    $intent.body+=' '
    $intent|ConvertTo-Json|Set-Content -LiteralPath $path
    $rejected=$false
    try {Invoke-RsApiIntent -IntentPath $path|Out-Null} catch {$rejected=$true}
    if(!$rejected){throw 'Changed retained body was sent'}
    'Passed protocol-2 client: exact UTF-8/whitespace intent, create-new, body/header IDs, one POST, polling, same-ID reconciliation, no retry after transport loss, tamper rejection.'
} finally {
    Remove-Module $module
    # Only files created by this test, after verifying the absolute workspace-independent temp root.
    if($root.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($root).StartsWith('rs-client-')){
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
