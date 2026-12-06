param(
    [Parameter(Mandatory = $true)][string]$ExpectedStationId,
    [Parameter(Mandatory = $true)][string]$ExpectedAssemblyPath
)
$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:8766'
$tokenFile = Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'
$headers = @{ 'X-RobotStudio-Token' = (Get-Content -Raw -LiteralPath $tokenFile).Trim() }

function Get-Status {
    Invoke-RestMethod "$base/api/status" -Headers $headers -TimeoutSec 5
}
function Submit-Scene([string]$route, [hashtable]$payload) {
    $requestId = [guid]::NewGuid().ToString('N')
    $writeHeaders = @{} + $headers
    $writeHeaders['X-RobotStudio-Request-Id'] = $requestId
    # One submission only. A timeout does not authorize another ID or another write.
    $accepted = Invoke-RestMethod "$base$route" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body ($payload | ConvertTo-Json -Compress) -TimeoutSec 10
    if ($accepted.jobId -cne $requestId) { throw "Unexpected job ID; inspect $requestId before any retry." }
    $deadline = (Get-Date).AddSeconds(25)
    do {
        $job = Invoke-RestMethod "$base/api/jobs/$requestId" -Headers $headers -TimeoutSec 5
        if ($job.status -in @('done', 'failed')) { return $job }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "Job $requestId is still pending; inspect it before any retry."
}
function Send-Scene([string]$route, [hashtable]$payload) {
    $job = Submit-Scene $route $payload
    if ($job.status -ne 'done' -or $job.outcomeUncertain) { throw "Job $($job.jobId) failed at $($job.stage); inspect actual state." }
    return $job.result
}
function Expect-Rejection([string]$route, [hashtable]$payload, [int]$expected) {
    try {
        $job = Submit-Scene $route $payload
        if ($expected -eq 409 -and $job.status -eq 'failed' -and -not $job.outcomeUncertain) { return }
    }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $expected) { return }
        throw
    }
    throw "Expected rejection from $route; inspect the station before any retry."
}

$status = Get-Status
$testRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\TestStations')).TrimEnd('\') + '\'
if ($status.mutationProtocolVersion -ne 2 -or -not $status.journalAvailable -or -not $status.stationFile -or -not $status.stationId -or
    $status.stationId -cne $ExpectedStationId -or
    [IO.Path]::GetFullPath($status.assemblyPath) -ine [IO.Path]::GetFullPath($ExpectedAssemblyPath) -or
    -not [IO.Path]::GetFullPath($status.stationFile).StartsWith($testRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($status.stationFile) -notmatch '^API_Core_Test_[0-9a-f]{32}\.rsstn$' -or
    $status.simulationState -notin @('Init', 'Ready', 'Stopped')) {
    throw 'Unexpected station, assembly or simulation state; no scene test was started.'
}

# These must fail before creating an object; never retry an uncertain mutation.
Expect-Rejection '/api/parts/box' @{ stationId = 'wrong'; name = 'invalid'; size = @(0.1, 0.1, 0.1); translation = @(0, 0, 0); rotation = @(0, 0, 0) } 409
Expect-Rejection '/api/parts/box' @{ stationId = $ExpectedStationId; name = 'invalid'; size = @(0, 0.1, 0.1); translation = @(0, 0, 0); rotation = @(0, 0, 0) } 400
Expect-Rejection '/api/parts/delete' @{ stationId = $ExpectedStationId; objectId = 'not-a-managed-object' } 409

$name = 'API_Smoke_' + [guid]::NewGuid().ToString('N')
$created = Send-Scene '/api/parts/box' @{ stationId = $ExpectedStationId; name = $name; size = @(0.2, 0.1, 0.1); translation = @(0, 0, 0); rotation = @(0, 0, 0) }
if (-not $created.objectId -or $created.stationId -cne $ExpectedStationId) { throw 'Create response is ambiguous; inspect the station.' }
$objectId = $created.objectId
$list = Invoke-RestMethod "$base/api/objects" -Headers $headers -TimeoutSec 5
$objects = @($list.objects | Where-Object { $_.id -ceq $objectId -and $_.name -ceq $name })
if ($list.stationId -cne $ExpectedStationId -or $objects.Count -ne 1) { throw 'Created object was not verified; inspect the station.' }

$null = Send-Scene '/api/parts/move' @{ stationId = $ExpectedStationId; objectId = $objectId; translation = @(0.3, 0.2, 0.1); rotation = @(0.1, 0.2, 0.3) }
$list = Invoke-RestMethod "$base/api/objects" -Headers $headers -TimeoutSec 5
$objects = @($list.objects | Where-Object { $_.id -ceq $objectId })
if ($list.stationId -cne $ExpectedStationId -or $objects.Count -ne 1) { throw 'Moved object was not found; inspect the station.' }
$o = $objects[0]
if ([math]::Abs($o.translation.x - 0.3) -gt 0.000001 -or [math]::Abs($o.translation.y - 0.2) -gt 0.000001 -or
    [math]::Abs($o.translation.z - 0.1) -gt 0.000001 -or [math]::Abs($o.eulerZYX.x - 0.1) -gt 0.000001 -or
    [math]::Abs($o.eulerZYX.y - 0.2) -gt 0.000001 -or [math]::Abs($o.eulerZYX.z - 0.3) -gt 0.000001) {
    throw 'Move did not match the requested world pose; inspect the station.'
}

$null = Send-Scene '/api/parts/delete' @{ stationId = $ExpectedStationId; objectId = $objectId }
$list = Invoke-RestMethod "$base/api/objects" -Headers $headers -TimeoutSec 5
if ($list.stationId -cne $ExpectedStationId -or @($list.objects | Where-Object { $_.id -ceq $objectId }).Count -ne 0) {
    throw 'Deletion was not verified; inspect the station.'
}
Write-Output 'Scene checks passed: rejection, create, world pose and delete. The station may be dirty.'
