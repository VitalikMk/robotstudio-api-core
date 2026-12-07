# PowerShell 7+: intents are durable local files, never token/header dumps.
Set-StrictMode -Version Latest

function Write-RsNewJson {
    param([string]$Path, $Value)
    $stream=[IO.FileStream]::new($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try {
        $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($Value | ConvertTo-Json -Depth 40))
        $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true)
    } finally { $stream.Dispose() }
}

function Read-RsIntent {
    param([string]$IntentPath)
    $intent=Get-Content -Raw -LiteralPath $IntentPath -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    if ($intent.version -ne 1 -or $intent.requestId -cnotmatch '^[0-9a-f]{32}$' -or
        $intent.route -cnotmatch '^/api/[a-z][a-z0-9/-]*$' -or $intent.body -isnot [string]) { throw 'Invalid retained intent' }
    if([IO.Path]::GetFileName($IntentPath) -cne ($intent.requestId+'.intent.json')){throw 'Intent filename and ID disagree'}
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($intent.route+"`n"+$intent.body)))
    if($hash -cne $intent.fingerprint){throw 'Retained route/body changed; do not send'}
    return $intent
}

function New-RsApiIntent {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Route,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Json, [string]$RequestId)
    if($Route -cnotmatch '^/api/[a-z][a-z0-9/-]*$'){throw 'Expected a local /api/ route'}
    if([Text.Encoding]::UTF8.GetByteCount($Json) -gt 4096){throw 'Body exceeds protocol limit'}
    $bodyId=$null
    if($Route -eq '/api/station/create-test') {if($Json.Length -ne 0){throw 'Expected empty body'}}
    else {
        $doc=[Text.Json.JsonDocument]::Parse($Json)
        try {
            if($doc.RootElement.ValueKind -ne [Text.Json.JsonValueKind]::Object){throw 'Expected JSON object'}
            $ids=@($doc.RootElement.EnumerateObject() | Where-Object Name -CEQ 'requestId')
            if($ids.Count -gt 1){throw 'Duplicate body requestId'}
            if($ids.Count -eq 1){$bodyId=$ids[0].Value.GetString(); if($bodyId -cnotmatch '^[0-9a-f]{32}$'){throw 'Invalid body requestId'}}
        } finally {$doc.Dispose()}
    }
    if($bodyId -and !$RequestId){$RequestId=$bodyId}
    if(!$RequestId){$RequestId=[guid]::NewGuid().ToString('N')}
    if($RequestId -cnotmatch '^[0-9a-f]{32}$' -or ($null -ne $bodyId -and $RequestId -cne $bodyId)){throw 'Invalid or mismatched request ID'}
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Route+"`n"+$Json)))
    # Caller chooses an evidence directory outside the API source tree.
    if(!(Test-Path -LiteralPath $Directory -PathType Container)){throw 'Create the evidence directory first'}
    $path=Join-Path $Directory ($RequestId+'.intent.json')
    Write-RsNewJson $path ([ordered]@{version=1; requestId=$RequestId; route=$Route; body=$Json; fingerprint=$hash; createdUtc=[DateTimeOffset]::UtcNow})
    return $path
}

function Invoke-RsHttp {
    param([string]$Method,[string]$Route,[AllowNull()][string]$Body,[string]$RequestId,[string]$TokenPath,[int]$TimeoutSec=15)
    $headers=@{'X-RobotStudio-Token'=(Get-Content -Raw -LiteralPath $TokenPath -ErrorAction Stop).Trim()}
    if($RequestId){$headers['X-RobotStudio-Request-Id']=$RequestId}
    $arguments=@{Uri=('http://127.0.0.1:8766'+$Route); Method=$Method; Headers=$headers; TimeoutSec=$TimeoutSec;
        ErrorAction='Stop'; SkipHttpErrorCheck=$true}
    if($Method -eq 'POST'){$arguments.ContentType='application/json'; $arguments.Body=[Text.Encoding]::UTF8.GetBytes($Body)}
    try {$response=Invoke-WebRequest @arguments}
    catch {throw 'Local API transport failed; read the retained request ID. No automatic POST retry was issued.'}
    try {$value=$response.Content | ConvertFrom-Json -ErrorAction Stop}
    catch {throw 'Local API returned invalid JSON; inspect the retained request ID'}
    return [pscustomobject]@{status=[int]$response.StatusCode; value=$value}
}

function Receive-RsApiJob {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$IntentPath, [ValidateRange(1,3600)][int]$TimeoutSec=90,
        [ValidateRange(50,60000)][int]$PollMilliseconds=500,
        [string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'))
    $intent=Read-RsIntent $IntentPath
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds($TimeoutSec)
    do {
        $response=Invoke-RsHttp -Method GET -Route ('/api/jobs/'+$intent.requestId) -TokenPath $TokenPath
        if($response.status -ne 200){throw "Job lookup HTTP $($response.status); retain intent, do not infer nonexecution"}
        $job=$response.value
        if($job.jobId -cne $intent.requestId -or $job.status -notin @('queued','running','done','failed')){throw 'Unexpected job representation'}
        if($job.status -in @('done','failed')) {
            $state=$null; $stateAvailable=$false
            if($job.status -eq 'failed' -or $job.outcomeUncertain) {
                # Best-effort read only, using the SAME ID. Native work may delay this UI read.
                try {
                    $current=Invoke-RsHttp -Method GET -Route ('/api/jobs/'+$intent.requestId+'/state') -TokenPath $TokenPath
                    if($current.status -eq 200){$state=$current.value; $stateAvailable=$true}
                } catch { }
            }
            $receipt=[ordered]@{requestId=$intent.requestId; job=$job; state=$state; stateAvailable=$stateAvailable; recordedUtc=[DateTimeOffset]::UtcNow}
            $file=Join-Path (Split-Path -Parent $IntentPath) ($intent.requestId+'.result-'+[guid]::NewGuid().ToString('N')+'.json')
            Write-RsNewJson $file $receipt
            return [pscustomobject]@{Job=$job; State=$state; StateAvailable=$stateAvailable; ReceiptPath=$file}
        }
        Start-Sleep -Milliseconds $PollMilliseconds
    } while([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Job $($intent.requestId) did not finish in the polling window. Resume Receive-RsApiJob with the same IntentPath; no POST was retried."
}

function Invoke-RsApiIntent {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$IntentPath, [ValidateRange(1,3600)][int]$TimeoutSec=90,
        [string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'))
    $intent=Read-RsIntent $IntentPath
    # A failed attempt receipt or lost response still leaves the exact original intent on disk.
    $attempt=Join-Path (Split-Path -Parent $IntentPath) ($intent.requestId+'.attempt-'+[guid]::NewGuid().ToString('N')+'.json')
    Write-RsNewJson $attempt @{requestId=$intent.requestId; attemptedUtc=[DateTimeOffset]::UtcNow}
    try { $accepted=Invoke-RsHttp -Method POST -Route $intent.route -Body $intent.body -RequestId $intent.requestId -TokenPath $TokenPath }
    catch {
        # A lost POST response is ambiguous. Reconcile only by retained-ID GET; never submit again here.
        return Receive-RsApiJob -IntentPath $IntentPath -TokenPath $TokenPath -TimeoutSec $TimeoutSec
    }
    if($accepted.status -ne 202 -or $accepted.value.jobId -cne $intent.requestId){throw "Admission HTTP $($accepted.status); preserve original intent; do not replace its ID"}
    Receive-RsApiJob -IntentPath $IntentPath -TokenPath $TokenPath -TimeoutSec $TimeoutSec
}

function Get-RsApiResource {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Route,
        [string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'))
    if($Route -cnotmatch '^/api/[a-zA-Z0-9/{}%-]+$'){throw 'Expected a local /api/ GET route'}
    $response=Invoke-RsHttp -Method GET -Route $Route -TokenPath $TokenPath
    if($response.status -ne 200){throw "GET $Route HTTP $($response.status)"}
    return $response.value
}

Export-ModuleMember -Function New-RsApiIntent,Invoke-RsApiIntent,Receive-RsApiJob,Get-RsApiResource
