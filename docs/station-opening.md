# Opening a selected station through the API

`POST /api/station/open` accepts the full path to an existing local `.rsstn`.
It no longer requires `%LOCALAPPDATA%/RobotStudioApiCore/TestStations` or an
`API_Core_Test_*` filename. Files may be on another local drive and have spaces
or Unicode in their names. The API still uses `127.0.0.1:8766` and the existing
token.

This change requires updating the add-in and safely restarting RobotStudio.
In the new version, `GET /api/status` reports
`stationOpenPathScope: "LocalAbsoluteRsstn"`. Replacing only the PowerShell scripts
does not update an already loaded DLL.

## Known limitation

On RobotStudio 26.3.11844.1, opening after normal host initialization has passed
acceptance, but cold `Station.LoadAsync` fails in `GeoPart.Facet`. In the installed
version, the geometry service is registered when the Station subsystem initializes,
while a plugin with `Dependencies=None` may run earlier. Changing the dependency
to `Station` only delays API startup until the subsystem loads; it does not by
itself enable cold opening through the API.

Cold opening has an optional **`initializeHost:true`** mode (default false).
Before the single LoadAsync call, it runs the API's existing `FileNewStation`
command, waits for readiness, saves the empty initialization station to
`TestStations/<requestId>/API_Core_Test_<requestId>.rsstn`, and closes only that
clean empty station. Both created files, the initial host file and the API copy,
remain on disk; their paths are returned in `result.hostInitialization.creation`.
It then rechecks the empty host and input SHA and loads the requested file.
This is an explicit initialization workaround, not a fix inside the SDK. Live
acceptance of the new mode is pending. No private API or repeated LoadAsync calls
are used.

If the initialization station changes, other projects appear, or closing cannot
be confirmed, the operation stops without loading the input file. If a later step
fails, the initialization file still remains at the path containing the original
requestId. An already open user station blocks the operation before initialization
station creation.

After a failure, retain the original ID, job/state, and local stack trace. Do not
change IDs to retry opening after an uncertain outcome.

## Preparation

Requires `projects=[]`, no active project, an inactive simulator, and time=0.
The API does not close or save pre-existing projects. First check documents,
unsaved work, controller state, and simulation results. If a station is dirty
after diagnosis, do not reset its dirty flag or close it with loss of state.

Select a trusted file. RobotStudio may start associated virtual controllers when
loading it. `acknowledgeControllerStartup:true` is required even with
`readOnly:true`; read-only mode does not guarantee the absence of startup effects
or authorize RAPID, motors, or motion. Current acceptance scenarios require
controller-free stations. Do not open protected ST_Palletizing_80* stations for
testing.

## Request and PowerShell 7

```json
{
  "requestId": "112233445566778899aabbccddeeff00",
  "stationFile": "D:\\Stations\\My station.rsstn",
  "expectedSha256": "<64 hex SHA-256 of the selected file>",
  "acknowledgeControllerStartup": true,
  "readOnly": true,
  "initializeHost": true
}
```

`readOnly` is an optional boolean, default false for compatibility.
`initializeHost` is also a strict boolean. False or omission retains direct loading
for an already initialized RobotStudio host. True creates an initialization station
even on a warm host, so enable it only when needed.
The path must be absolute, up to 1024 characters. UNC/network paths, devices,
ADS streams, relative paths, links/junctions, and ambiguous Windows names are
rejected. The server does not expand environment variables or search the computer
by filename. Copy/Save As still create new files in API TestStations.

Create your own new evidence directory outside the source tree once, for example
`D:/tuke_work/RoboStud/test_core_api/open-my-station`. Then run:

```powershell
Import-Module ./scripts/RobotStudioApi.psm1 -Force
$file = 'D:\Stations\My station.rsstn'
$id = [guid]::NewGuid().ToString('N')
$json = [ordered]@{
  requestId = $id
  stationFile = [IO.Path]::GetFullPath($file)
  expectedSha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
  acknowledgeControllerStartup = $true
  readOnly = $true
  initializeHost = $true
} | ConvertTo-Json -Compress

$intent = New-RsApiIntent -Directory 'D:/tuke_work/RoboStud/test_core_api/open-my-station' `
  -Route '/api/station/open' -Json $json
$receipt = Invoke-RsApiIntent -IntentPath $intent
$receipt.Job

# After a lost response, only read the original ID:
$receipt = Receive-RsApiJob -IntentPath $intent
```

The client reads the token when sending a request. If LOCALAPPDATA is redirected,
provide the actual `-TokenPath`. Admission returns `202/jobId`; the final result
is inside job.result. Exact JSON and the UUID must already be on disk before POST.
Do not change the body for an existing ID; readOnly is part of the exact operation
fingerprint.
initializeHost is also part of the fingerprint: do not add it to a retained
failed/uncertain intent. After an uncertain open, do not use this flag to recover
the same process; first inspect the actual state and arrange a safe new session.

## Verification and diagnosis

A job with status=done/outcomeUncertain=false returns stationId, stationFile,
actual readOnly, sha256, stationDirty, openedProjectIds, controllers, and mappings.
Check both the ID and path against fresh GET status/projects/simulation/controllers
responses, and read objects by ID. The presence of the right file alone does not
establish a successful open. The hash is checked before and after loading; this
does not lock out external changes or verify every dependency. The API does not
save the input station or invoke controller start, RAPID, motor, synchronization,
or simulation commands. Explicit initializeHost mode saves only its own empty
initialization station as described above.

A failure after the SDK call may leave a loaded station or file handle;
outcomeUncertain requires checking the actual state. The additional local file
`%LOCALAPPDATA%/RobotStudioApiCore/Diagnostics/StationOpen/<jobId>.failure.json`
contains bounded exception types/HResults/stacks, without exception messages,
headers, or the token. It is not sent over HTTP and does not replace job/state.

For an open job, GET jobs/id/state may hash only the exact input `.rsstn` retained
in that request, even outside TestStations. It does not open the file in the SDK,
change the job outcome, or create a new POST.
