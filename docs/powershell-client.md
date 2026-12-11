# Protocol 2 PowerShell client

Import `scripts/RobotStudioApi.psm1` in PowerShell 7. It exports New-RsApiIntent,
Invoke-RsApiIntent, Receive-RsApiJob and Get-RsApiResource, using only
http://127.0.0.1:8766.
It reads token.txt at request time; no token or authentication header is stored.

```powershell
Import-Module .\scripts\RobotStudioApi.psm1
# Create/use an evidence directory outside the API repository.
$intent = New-RsApiIntent -Directory 'D:\my-api-evidence' `
    -Route '/api/objects/place' -Json $exactJson
$receipt = Invoke-RsApiIntent -IntentPath $intent -TimeoutSec 90
$receipt.Job # inspect status, outcomeUncertain and result
# After timeout or a lost response: resume read-only with the SAME saved intent.
$receipt = Receive-RsApiJob -IntentPath $intent
# Read-only discovery; no persistent mutation job or automatic retry.
$status = Get-RsApiResource -Route '/api/status'
```

New-RsApiIntent saves a versioned intent with lowercase N UUID, route, **exact JSON
string**, protocol fingerprint and timestamp. It uses CreateNew and Flush(true),
before any network access, and refuses an existing filename. It does not reorder
or reserialize the body. Header-ID operations can generate an ID automatically;
body-ID operations must already contain requestId in their exact JSON. The client
retains that body ID and also sends a matching header. A supplied RequestId must
match the body's ID. create-test requires an explicitly empty Json string.

Invoke-RsApiIntent checks filename/ID and body/route fingerprint before sending,
writes a new attempt record, then issues exactly one POST with UTF-8 bytes.
Acceptance is 202 with the retained jobId. It polls GET until terminal status.
A lost/invalid POST response triggers only retained-ID GET reconciliation, never
another POST. A missing job/503/transport error is not proof of nonexecution;
the client preserves the intent and throws. Admission errors such as 400/409
also throw without changing IDs. The server remains the schema authority.

Each explicit invocation sends one POST, even if an attempt file already exists.
Invoke-RsApiIntent is not a read-only resume operation: use Receive-RsApiJob after
an earlier send, timeout, failure or uncertain outcome. Same-ID server replay does
not make repeated submission the recovery procedure. The station builder applies
its own attempt-file check and uses Receive-RsApiJob for previously attempted steps.

Receive-RsApiJob never sends POST. Terminal failed/uncertain jobs trigger a
best-effort GET jobs/id/state with that ID; stateAvailable=false records that the
observation could not be obtained. Each terminal receipt is written to a new file
with the job, nullable state and timestamp. Both success and failure are returned
as Job for caller inspection; failure is not automatically retried or converted
to success. Poll timeout throws with instructions to resume read-only. TimeoutSec
limits the polling window, not native execution or the current HTTP/state read.

Intents, attempt files and receipts are user data. Do not delete/rewrite them to
make an uncertain operation executable again. Filesystem ownership still controls
them; the fingerprint detects accidental route/body changes, not malicious users.
No station state, controller startup authorization or model safety is inferred by
this transport module. Establish route-specific guards before preparing a request.

Get-RsApiResource accepts a local `/api/` route and sends one GET with the current
token. It returns the parsed representation only for HTTP 200; other responses
throw. It neither creates intent/receipt files nor infers success from errors.
The [static station builder](station-builder.md) composes these four functions.

`tests/Test-ProtocolClient.ps1` tests transport-loss behavior with an in-process
mock: exact whitespace/Unicode retention, IDs, non-overwriting files, one POST,
polling and read-only same-ID reconciliation. It requires no ABB runtime, token,
network or Pester installation. Existing scene scripts are not silently migrated;
they can adopt the module individually with their own safety checks preserved.

A live pass used this module for guarded Save As, World/frame placement, frame
creation/shift, exact replay and save. It also retained and reconciled a failed/
uncertain cold SDK open and a failed reachability precondition with the same IDs.
No automatic repeated POST was sent. Transport-loss recovery remains mock-tested;
the live pass did not deliberately sever the API connection during a mutation.
