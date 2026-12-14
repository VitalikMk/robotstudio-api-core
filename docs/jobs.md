# Persistent mutation jobs (protocol 2)

Every accepted POST now returns **202 `{jobId}`**, with a relative `Location`
header on first admission. This includes formerly synchronous station creation,
scene edits, targets, paths, tools, grippers, frames, workobjects and station save.
The [CAD part import](cad-import.md) route also uses header-based IDs and the same
durable admission/replay rules. File bytes are verified at execution, not on replay.
Object placement and the read-only reachability computation also use header IDs
and this job protocol; their operation-specific model effects differ. The optional
[PowerShell client](powershell-client.md) retains exact intents and reconciles by ID.
GET representations and mutation payload fields are unchanged. Mutation success
payloads now appear in `GET /api/jobs/{jobId}.result` when status is `done`.

## Migration and request identity

Generate and retain a lowercase UUID in 32-hex `N` form **before** sending any POST.
Robot import, simulation, station copy/save-as/open retain `requestId` in their
JSON body. All other POST routes require `X-RobotStudio-Request-Id` with that ID;
do not add it to their strict JSON bodies. If the header accompanies a body ID,
the values must match. Missing/invalid IDs, malformed JSON, unknown fields and
invalid body sizes/media types return 400 before admission.

```powershell
$id = [guid]::NewGuid().ToString('N') # persist this ID before sending
$headers = @{'X-RobotStudio-Token'=$token; 'X-RobotStudio-Request-Id'=$id}
$accepted = Invoke-RestMethod 'http://127.0.0.1:8766/api/station/create-test' -Method Post -Headers $headers -Body ''
Invoke-RestMethod "http://127.0.0.1:8766/api/jobs/$id" -Headers $headers
Invoke-RestMethod "http://127.0.0.1:8766/api/jobs/$id/state" -Headers $headers
```

Request IDs share one namespace across **all** POST routes for this local user.
Equivalence is SHA-256 of route + newline + decoded UTF-8 JSON text (including
whitespace/property order); create-test has an empty body. Same ID, route and
body always return the recorded job, including after failure, Undo or restart.
Different route/body with that ID returns 409. Never change the ID to retry an
unknown or uncertain action automatically. Requests from builds before protocol 2
have no durable record: an unknown ID is not proof of nonexecution.

This changes callers that expected synchronous 200/409/500 or sent no request ID.
Check `GET /api/status.mutationProtocolVersion == 2`, adopt IDs and poll to a terminal
status before using `result`. Preconditions are checked on the UI worker; their
failure is now `202` followed by a failed job, rather than a synchronous 409.
HTTP 401/403/405, parse-time 400 and ID-conflict 409 remain admission errors.
Queue/journal capacity and journal unavailability return 503 without admitting new
work. This is a local experimental contract migration, not a compatible schema-only
addition. API Core owns it; ABB's model remains authoritative for current state.

## Persistence and interruption

Records live under `%LOCALAPPDATA%\RobotStudioApiCore\Jobs`, outside the source
repository. They include route, request JSON, fingerprint, status, stage, safe
diagnostic type/HResult, observed state and result. Authentication tokens/headers
are never recorded. Treat these local files as station data. An exclusive owner
lock prevents two writers. Updates flush a temporary file before replacing the
record. Admission is persisted before returning 202; running/checkpoint state is
persisted before the next SDK or filesystem side effect.

Completed records and IDs do not expire automatically. Capacity is 10,000 retained
jobs, with a separate 20-item work queue. At capacity new work is rejected; records
are not evicted to make a previously used ID executable again. There is deliberately
no API for clearing records or resuming jobs. Back up the journal with station data;
manual deletion/loss invalidates its replay guarantees. Hardware/power-loss and
filesystem durability beyond ordinary process restart are not guaranteed.

On restart, `queued` becomes `failed`, `recovered:true`, `outcomeUncertain:false`:
the worker had not started it. `running` becomes `failed`, `recovered:true`,
`outcomeUncertain:true`: inspect its stage and actual state. **Neither is resumed.**
Persisted `done`/`failed` remain unchanged. No motion, controller startup, save or
model change is issued while recovering records.

An unreadable/corrupt journal disables all new mutations, with 503 for unknown job
lookups; the listener and station reads remain available. A checkpoint failure
prevents the next side effect. A failure writing completion can follow a successful
SDK action; in-memory job evidence reports failure/uncertainty, further writes are
disabled, and the previous durable running record remains conservative on restart.
This is at-most-once admission/execution while records survive, **not an atomic
transaction spanning the ABB model and filesystem**. The journal does not save
the station or controller data, restore Undo or the session part-edit registry.

## Status and reconciliation

`GET /api/jobs/{id}` works without a station and outside the UI queue. Fields:
`jobId`, `status` (`queued/running/done/failed`), `result`, `error`,
`outcomeUncertain`, `operation`, `stage`, `observation`, `recovered`, nullable
`diagnostic:{exceptionType,hResult}`, `journalAvailable`, `durable`.
No exception messages/stacks or credentials are returned. Stage names are diagnostic
strings, not workflow commands; clients must tolerate additional stages.

`GET /api/jobs/{id}/state` is a read-only UI-queue observation. It returns the job,
expected station ID, nullable `activeStationMatches`, current station/project IDs,
dirty/file/controller/simulator state, recorded object IDs with nullable presence,
current name/type/parent/pose and Part geometry flag where applicable, plus test-file
existence/hash and nullable comparison with a recorded hash. No station is opened,
saved or switched. Lifecycle output files are hashed within the guarded API test
root; an open job may also hash its exact recorded local `.rsstn` input outside
that root, including after failure. No arbitrary path is accepted on GET. Missing
or mismatched active stations produce unknown object presence, not “absent”. Root
object observations are capped at 256 with `objectsTruncated`; GET objects remains
available for full inspection.

When a job contains no recorded object IDs, reconciliation skips the SDK object
graph traversal entirely and returns an empty `objects` array. The same current
station observation and guarded file evidence are still returned. This removes
an unnecessary read; it does not establish the cause of the December 14 post-create
dirty transition or guarantee that later host events cannot change the station.
Independent `7e0206b` acceptance left a reopened controller-free checkpoint clean
across individual job, job/state, projects, objects and controllers GETs. Cold
creation and the original transition's root cause were not accepted by that run.

`completionFromModel:"NotInferred"` is deliberate: copies preserve IDs, a later
manual edit/save/Undo can change state, and matching IDs/names cannot prove an
interrupted multi-step mutation completed. Reconciliation never edits the job or
performs a retry. Preserve the job/receipt, inspect exact IDs/poses/files with the
route-specific GET, and decide the next action explicitly.

After a lost POST response, query the retained ID or resubmit the **exact same**
request with that ID to retrieve its job. A client timeout does not cancel admitted
work. Do not send a new ID merely because the response or job is unavailable.
Job polling remains available during long SDK work; model reconciliation and other
UI requests wait behind it. This API is not an emergency stop mechanism.
