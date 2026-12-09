# Station lifecycle

Experimental operations use public ABB `Project.OpenProjects`,
`Station.SaveCopyAs(path, false)`, `Station.SaveAs(path)` and awaited
`Station.LoadAsync(path, false)`. They affect project files and the open session.
They do not close projects, save controller data, duplicate controller systems,
or provide Undo. All POST routes use the [persistent job protocol](jobs.md).
API Core maintainers own this HTTP contract; RobotStudio owns model persistence.

Known limitation on RobotStudio 26.3.11844.1: calling `/api/station/open` from a
cold host with no station initialization produced `System.NullReferenceException`
in the SDK at `load-station`. The retained job is failed/outcomeUncertain=true;
projects remained empty, but the SDK retained a file handle. This does not
authorize another open request ID. Inspect the job, current host state and file
before choosing a separate recovery scenario. Ordinary host opening is separate
from this experimental SDK endpoint; cold creation testing does not validate
cold SDK opening. No automatic service initialization/private API workaround or
automatic retry is implemented.

Opening now accepts a caller-selected absolute local `.rsstn` outside TestStations,
including Unicode/spaces, and optional `readOnly`. Copy/Save As destinations remain
restricted to the API test root. This scope change does **not** fix the cold SDK
loader. See the [Russian opening guide](station-opening.md).

## Inventory before changing the session

`GET /api/projects` works without an active station. It returns:

- `activeProjectId`, nullable; `testStationDirectory`, absolute local path;
  `simulationState`, `simulationTimeMilliseconds`, and `timestampUtc`.
- `projects`, the complete current SDK collection in SDK enumeration order,
  without pagination or a stable ordering guarantee. Each entry has `projectId`,
  `name`, `projectType`, `projectFile` (nullable), `isActive`, `isDirty`, `readOnly`,
  `stationId`, `controllerCount` and `transientObjectCount` (last three nullable
  for non-station projects).
- Each entry has `controllerDataStatus`: `NotApplicable` for a station without
  controllers, otherwise `Unknown`; `closeAssessment: "RequiresManualReview"`;
  and `closeBlockers`, a list of known conditions or verification gaps.
- Top-level `closesProjects`, `editorBuffersVerified`, `controllerDataVerified`
  are all `false`.

Blockers can include `UnsavedProjectChanges`, `ProjectHasNoSavedFile`,
`NonStationProjectNotInspected`, `ControllerDataNotVerified`, `TransientObjects`,
`SimulatorActive`, `SimulationResultsMayExist`, and `EditorBuffersNotVerified`.
The last is always present: SDK project dirty state does not inspect every
editor buffer. A clean project does not establish that RAPID edits, controller
data, simulation recordings or other documents have been preserved. This route
neither saves nor closes anything. Review these other data manually before closing
RobotStudio. No automatic close endpoint is provided.

## Copy and Save As

`POST /api/station/copy` and `POST /api/station/save-as` accept:

```json
{"requestId":"00112233445566778899aabbccddeeff","stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","name":"FixtureTrial"}
```

All fields are required. `requestId` is a lowercase 32-hex UUID. `stationId`
is a nonempty string up to 128 characters and must exactly match the active SDK
station ID. `expectedStationFile` is the current absolute file string from status
(up to 1024 characters, compared case-insensitively without normalization), or
explicit JSON `null` for a station never saved before. Omitting it is invalid.
`name` is 1–48 ASCII letters, digits or underscores: a filename label, not a
requested change to the station's name.

Both routes require an unprotected active station, inactive simulator
(`Init`, `Ready`, `Stopped`), and confirmed `Stopped` RAPID and `MotorsOff` for
every station controller. Unknown controller state rejects the operation.
Other open projects remain open. No station changes are made to prepare a save.

Output is restricted to
`<testStationDirectory>/<requestId>/API_Core_Test_<name>.rsstn`.
The request directory must not already exist. Existing files are never selected
as destinations; no arbitrary destination path or overwrite switch is accepted.
The root is `%LOCALAPPDATA%/RobotStudioApiCore/TestStations` and is reported by
inventory. Links/junctions at existing ancestors, network paths, alternate data
streams and paths outside this directory are rejected. This is local working
storage, not a sandbox against other local processes. Do not modify its files
concurrently with these operations.

Copy saves the current model, including its unsaved model changes, with geometry.
It verifies that the active source file and its original dirty flag remain
unchanged. Save As saves the model to the new path, verifies that this is now the
active station file and that the station is clean. The previous file is retained.
Neither route changes other projects or saves their edits.

A completed job result contains `stationId`, `operation` (route), `stationFile`
(destination), `sha256` (uppercase SHA-256), `activeStationFile`, `stationDirty`,
`sourceWasDirty`, `saved: true`, `controllerCount`, and these limitations:
`objectIdsRegenerated: false`, `controllerSystemsCopied: false`,
`controllerDataSaved: false`. Copying a station does not produce an independent
controller. Controller system references and SDK object IDs are retained;
do not identify a saved copy by station ID alone.

Hashing opens the file for read with `FileShare.ReadWrite | FileShare.Delete`,
compatible with RobotStudio retaining a write handle on its active station.
It does not close the station, release its locks or repeat Save As. Hashing still
fails if a file genuinely denies reading; an empty or fabricated hash is never
returned. A hash is a read of the saved bytes, not a filesystem-wide transaction:
do not save or replace the file concurrently from another process.

## Open a saved local station

`POST /api/station/open` accepts:

```json
{"requestId":"112233445566778899aabbccddeeff00","stationFile":"D:\\Stations\\Моя станция.rsstn","expectedSha256":"<64 hex SHA-256>","acknowledgeControllerStartup":true,"readOnly":true}
```

All fields except `readOnly` and `initializeHost` are required. `readOnly` is an optional strict boolean,
default false to preserve existing requests. File string length is at most 1024;
SHA-256 must be 64 hexadecimal characters, compared case-insensitively. File must
be an existing absolute local `.rsstn`, with no fixed directory or filename prefix.
Spaces/Unicode and other local drives are supported by the path policy. Relative,
UNC/device/stream paths, reserved or ambiguous Windows path segments, links/
junctions at existing ancestors and ST_Palletizing_80* filenames are rejected.
The file is hashed before and after SDK load; external dependencies are not hashed.
These observations are not an atomic lock against other processes rewriting input.

Opening requires **no open SDK projects**, no active project, inactive simulator,
and zero simulator time. It does not close or replace an existing project or clear
simulation results. `acknowledgeControllerStartup: true` is required; false, null
or omission is invalid. This acknowledges possible host/controller startup
effects; it is not an instruction to start RAPID or motors and does not replace
an agreed test scenario. Do not call this route on a station with a controller
until its startup, stop and recovery scenario is authorized. Use a controller-free
station for static lifecycle checks.

Optional `initializeHost: true` explicitly creates, saves and closes a request-owned
empty test station before the single SDK load, to initialize a cold host. It defaults
to false. Existing projects still block the operation; initialization files are
preserved. See [station-opening.md](station-opening.md) for effects and pending live acceptance.

The bridge awaits SDK load with the requested read-only mode on the UI context,
checks the exact loaded file and project set (the Station plus only its actually
referenced read-only GraphicComponentLibraries),
activates the station, and creates its own graphical view, as `create-test` does.
This does not promise the full native project-window workflow. It does not call
controller start, RAPID, motor, synchronization or simulator commands.

The completed result contains `stationId`, `stationFile`, `stationDirty`,
`opened: true`, `controllerStartupAcknowledged: true`, `readOnly` (actual mode),
`sha256`, `openedProjectIds`, `simulationState`,
`controllers` (the `/api/controllers/state` representation), `mappings`
(`controllerId`, `mappingState`, `systemState`, `mechanicalUnits` with `name` and
`robotId`, nullable if unmapped), and an inspection reminder. An open success
means loaded, not ready for edits: inspect mapping, RAPID, motors and dirty state
again. Unavailable controller state is unknown, never inferred stopped/off.

Failures after SDK invocation attempt a local diagnostic file under
`%LOCALAPPDATA%/RobotStudioApiCore/Diagnostics/StationOpen/<jobId>.failure.json`.
It records up to eight exception types/HResults/stacks (12000 chars each), never
exception messages, request JSON, tokens or headers. Existing files are not replaced;
logging failure does not mask the operation error. HTTP diagnostics remain limited
to type/HResult. This is evidence for cold-start diagnosis, not automatic recovery.

`GET /api/jobs/{id}/state` may hash this open job's exact recorded input station
outside TestStations, including after failure. It does not open/save the file or
accept an arbitrary path on GET. Other lifecycle file evidence stays in TestStations.

## Cold creation

POST `/api/station/create-test` requires an explicitly empty body and
`X-RobotStudio-Request-Id`. It uses public
[CommandBarButton.ExecuteAsync](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Environment.CommandBarButton.html)
with Programmatic reason for the fixed installed `FileNewStation` command.
The host creates its native empty station/view and initializes its own services;
the bridge no longer assembles a Station and GraphicControl before host startup.
Command dispatch completion is not project readiness: the worker waits up to 45
seconds for an active saved station, no Station.IsLoading, and simulator Ready,
while allowing UI continuations to run. A timeout does not dispatch the command
again. The host initially writes its default project beneath the configured user
project directory (which may be outside the API test root). That original file is
reported as `hostCreatedFile` and preserved; Save As then writes the API test file.
The command ID is installation-specific and checked for presence/enabled state;
no generic command execution or fallback to private initializers is exposed.
No From Layout, VC, RAPID, motors or simulation is invoked.

Requires no open projects, no active project, inactive simulator and time zero.
Verifies exactly one empty editable station, then saves once to
`TestStations/<requestId>/API_Core_Test_<requestId>.rsstn`. A done result includes
station/name/ID/path, created=true, saved=true, clean flag, hash and creationMethod.
A failure retains its stage and actual project/file/dirty state; it does not close
projects, delete files or retry creation. Inspect the job-state endpoint for a
partially created result. New stations are not a controller provisioning API.

## Admission, failures and retries

Mutations require JSON with Content-Length 1–4096 bytes; unknown or duplicate
fields are rejected. HTTP admission returns `202 {"jobId":"<requestId>"}`.
Poll `GET /api/jobs/{jobId}` for `queued`, `running`, `done` or `failed`, plus
`result`, `error` and `outcomeUncertain`. A precondition failure after admission is
a failed job, not an HTTP 409. Errors before any filesystem/SDK mutation have
`outcomeUncertain: false`; errors after invocation have `true` and may leave an
open project, a new file, directory, changed active file or changed host state.
The bridge does not try to close or delete these after failure.

Job IDs share the [persistent journal](jobs.md) across all POST routes. IDs and
results survive process restart without automatic resumption. Same route/body/ID
replays the recorded job, including failures; another route/body gives 409. Output
directories additionally prevent overwriting earlier results if journal data is
lost outside the API. Inspect `GET /api/jobs/{id}/state`, projects and exact test
files before choosing another operation after uncertainty.

All routes retain token/host/origin policy (401/403); unsupported methods return
405. Invalid mutation bodies give 400; admission capacity gives 503. Inventory
uses the existing UI queue: 503 on timeout/capacity, 500 on read failure.
Mutations serialize with scene work on this queue, not with manual UI changes
or external file writers. Lifecycle payloads remain unchanged; all mutation callers must adopt protocol 2
as documented in jobs.md.

SDK references: [Project](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Project.html),
[Station](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Station.html).
