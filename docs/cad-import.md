# Experimental CAD part import

API Core owns this local contract. It lets a script import one user-supplied
ACIS `.sat` file as one root-level Part and place its CAD origin in World, without
a controller or motion. Assemblies, editing/deleting imported parts, other CAD
formats and library/SmartComponent/RSXML loading are outside this first stage.
ABB's current station model is authoritative; job results are historical receipts.

## Request and input files

`POST /api/parts/import-cad` uses the existing token, Host/Origin checks and
[mutation protocol 2](jobs.md): JSON up to 4096 bytes, required
`X-RobotStudio-Request-Id`, HTTP 202 `{jobId}`, then poll `GET /api/jobs/{jobId}`.
All fields below are required; unknown or duplicate fields fail admission with 400.
Do not put requestId in this JSON.

```json
{"stationId":"<exact active station ID>","expectedStationFile":"<exact active file from status, or null>","name":"Fixture","sourceFile":"fixture.sat","expectedSha256":"<64 hex characters>","scaleFactor":1,"coordinateSystem":"world","translation":[0.5,0,0.1],"rotation":[0,0,1.5707963267948966]}
```

Place the trusted input file manually in
`%LOCALAPPDATA%\RobotStudioApiCore\CadImports` (create the directory yourself).
The API does not upload, copy, download, modify or delete input files. `sourceFile`
is a filename, not a path: a 1–80 character ASCII letters/digits/underscore/hyphen
stem and `.sat` extension (case insensitive). Windows device names are rejected.
Subdirectories, absolute/UNC paths, alternate streams, links and junctions in the
file or any existing ancestor are rejected. Only `.sat` is allowed; renaming an
unsupported file does not convert it to ACIS. File content is parsed by ABB's native
geometry loader, not by an API library or script loader. Only use trusted CAD;
this local input policy is not a sandbox against the user owning the directory.

Input must be nonempty and at most 32 MiB (33,554,432 bytes). Supply its SHA-256
(either hex case); the worker checks the actual file before invoking the SDK and
holds a read handle that denies writing/deletion until import and placement end.
An existing write handle or a loader incompatible with read sharing fails the job;
there is no fallback to weaker sharing or automatic retry. Keep the input until
the job is terminal. Exact retained replay does not read the file again, even if
the source was subsequently changed or removed.

`stationId` and `name` are nonblank strings up to 128 characters.
`expectedStationFile` is null for an unsaved station, otherwise a nonblank string
up to 1024 characters, compared case insensitively with the active station file.
IDs alone are insufficient because station copies preserve them.

## Units, placement and guards

`coordinateSystem` must be `world`. Translation is metres and rotation is Euler
ZYX `[x,y,z]` radians, three finite numbers each with absolute value <= 10000.
The requested pose replaces the loaded Part transform; it does not centre the
geometry, align its bounds to the floor or preserve a source placement transform.
Internal CAD offsets remain relative to the Part origin.

ABB performs its normal SAT file conversion first. Required `scaleFactor` is a
finite uniform multiplier from 0.000001 through 1000000, applied **after** SDK
conversion about the Part origin. Use 1 to keep the SDK result. It is not a source
length-unit override: a CAD file's stored units and the SDK conversion determine
the unscaled dimensions. No units are guessed from the filename. Verify a known
dimension using the returned local bounds before relying on imported scale.

Before loading and again after the await, the worker requires the same active
station and file, writable station, no station loading, inactive simulator
(`Init/Ready/Stopped`), UI synchronization context, zero station controllers and
attachments, and a root name unused case insensitively. Protected
`ST_Palletizing_80*` station/file names remain blocked. These checks do not describe
external controllers. Loading does not start a controller, change active tool,
synchronize RAPID, move a robot or save the station.

The implementation calls public `Part.LoadAsync(string)`, checks detached CAD
geometry, then scales, attaches and places it in one Undo step. It never uses
`AddLibraryComponentAsync`, `ImportXmlAsync` or a generic command for this route.
Placement errors attempt Undo rollback. The API UI worker stays busy throughout
native import; it issues no concurrent model operations. Manual UI/add-in edits
are not serialized by that worker: do not edit the station during import. SDK
import has no API deadline/cancel endpoint; abandoning a wait while native work
continues would allow unsafe overlapping model operations. Job polling stays
available; other API model reads/edits wait behind import. Client timeouts do not
cancel the job.

## Result, failure and verification

A done job's result contains `stationId`, `objectId`, `name`, `sourceFile`,
uppercase `sha256`, `sourceBytes`, `scaleFactor`, descriptive `geometryUnits`,
actual `pose` (`reference:world`, `translation`, `rotation`),
`units` (`translation:m`, `angles:rad`, `bounds:m`),
`bounds.local` and `bounds.world` (`min`, `max`, `units:m`, `coordinateSystem`),
and `saved:false`. Bounds must be finite, ordered, nonempty along at least one
axis, and within +/-10000 metres. Bounds do not prove solid validity, collision
clearance or reachability. Imported parts are not added to the session box-edit
registry, so `/api/parts/move` and `/api/parts/delete` cannot edit them.
Newly executed imports now retain [Part creation provenance](objects.md#part-provenance-and-guarded-deletion)
for the separate guarded `/api/objects/delete` route; native acceptance is pending.

Precondition/file-policy failures are admitted jobs with `failed` and
`outcomeUncertain:false`. Any failure after the import checkpoint is conservatively
uncertain, including a station switch, null/empty geometry, invalid bounds or an
attempted rollback. A failed operation does not authorize another ID. Inspect its
stage, observation, `GET /api/jobs/{jobId}/state` and `GET /api/objects`. An
interrupted attach may leave a root object even without a result; observations
contain root IDs (up to 256). Detached geometry may have been allocated by the SDK
before attachment. No automatic cleanup, new import, save or deletion is issued.

The job's hash identifies bytes consumed, not the current contents of the input
path. Persistent identity/replay/recovery and journal failure behavior are unchanged.
`jobs/{id}/state` observes model IDs/pose/hasGeometry; it does not reopen CAD inputs
or infer job completion. A successful import still requires an explicit save to
persist the station, using a separate retained request ID.

This adds a POST route without changing existing request bodies or protocol 2.
Existing clients continue to work; strict consumers of route enums must add the new
operation. Offline tests cover parsing, route admission and file/hash/size/link/lock
guards. The Release build validates the public calls against SDK 26.3.11844.1.
On RobotStudio 26.3.11844.1, a live controller-free test imported an SDK-exported
100 x 50 x 20 mm SAT block with correct local/world bounds, World placement and
hasGeometry; scaleFactor=2 doubled dimensions. Exact replay added no object,
a wrong SHA-256 failed before import without model changes, and explicit station
save completed with a clean station. The larger block rendered in the viewport;
the two tests share a pose, so it occludes the smaller one. This is one native SAT
fixture on one installation, not general CAD/units compatibility evidence.
Subsequent host reopening and direct object-ID inspection confirmed both saved
Parts' geometry, poses and local/world bounds without import job lookups.
Undo of imported parts and appearance after reopening remain untested.

SDK references: [ABB CAD import example](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Geometry/ImportCADFilesExample.html),
[Part.LoadAsync and Scale](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Part.html),
[import concurrency and bounds](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.GraphicComponent.html).
