# Static station builder

The PowerShell builder composes the existing HTTP operations into one reproducible
static scene build. An agent translates a user's request into the specification;
the builder validates and executes that specification. It does not interpret prose,
choose missing engineering dimensions, or provide a new HTTP mega-operation.
API Core owns this client contract; RobotStudio's live model and saved file remain
authoritative. The add-in does not need rebuilding for this client feature.

Specification version 1 describes explicit objects. Version 2 adds reusable local
component catalogs and placement relative to named local anchors, expanded into
the same operations before execution. See the [Russian catalog guide](component-catalog.md)
and `docs/examples/catalog-station.json`. Existing version-1 plans remain unchanged.

## One command

Requires PowerShell 7+, the running local API with protocol 2 and its current token,
and the robot/CAD assets referenced by the specification. Start with **no open
projects** for mode `new`. The builder never closes existing work. For a selected,
already empty test station, use `existing-empty` below.

```powershell
./scripts/Build-Station.ps1 -SpecificationPath ./docs/examples/static-station.json `
    -RunDirectory D:/tuke_work/RoboStud/test_core_api/my-new-build
```

`RunDirectory` must not exist and must be outside the API source tree. It retains
the exact specification, fixed step IDs, exact protocol-2 intents, attempt markers,
receipts, and final `result.json`. Supply a new directory for a genuinely new build.
The example's robot model is installation-specific: obtain an exact available
`model` from `GET /api/library/robots`, or remove that object for a geometry-only
scene. Catalog membership is checked before any mutation; it is not proof of a
library's internal model or licensing compatibility.

`-PrepareOnly` validates local syntax and persists the plan without HTTP calls.
Executing a prepared or interrupted plan takes **only** its existing directory:

```powershell
./scripts/Build-Station.ps1 -RunDirectory D:/tuke_work/RoboStud/test_core_api/my-new-build
```

`-TokenPath` may select the actual running host's token file. `-CadDirectory` is
the local path to that host's fixed `RobotStudioApiCore/CadImports` directory;
it does not configure or override the server's import directory. Both default to
the current process's LOCALAPPDATA, which a sandbox can redirect. The API remains
fixed to `http://127.0.0.1:8766`; no remote controller or arbitrary server is selected.
Never include tokens in specifications, command output or evidence.

## Specification

Strict JSON, maximum 256 KiB; unknown, duplicate/case-ambiguous fields and null
required values are rejected. Version 1 accepts 1–64 objects and at most one robot.
Object keys are case-sensitive symbolic references, ASCII letter followed by up to
47 letters/digits/underscores, unique ignoring case. `station` is reserved.
Display names must be nonblank, at most 128 characters and unique ignoring case.
Robot names come from ABB's library; no rename is implied.

```json
{
  "version": 1,
  "name": "StaticCell",
  "units": {"translation": "m", "angles": "rad"},
  "station": {"mode": "new"},
  "objects": [
    {"key":"fixture","kind":"frame","name":"FixtureFrame",
     "pose":{"reference":"world","translation":[0.4,0,0.3],"rotation":[0,0,1.5707963267948966]}},
    {"key":"product","kind":"box","name":"Product","size":[0.1,0.05,0.02],
     "pose":{"reference":"frame","frame":"fixture","translation":[0.1,0.05,0],"rotation":[0,0,0]}}
  ]
}
```

`name` is a Save As filename label, 1–48 ASCII letters/digits/underscores. The
destination is the guarded API test root with the usual `API_Core_Test_` prefix;
it is not an arbitrary destination or station rename. Protected names are refused.

Alternatively `station` is exactly:

```json
{"mode":"existing-empty","stationId":"<exact GUID>","expectedStationFile":"<absolute saved API test file>"}
```

This requires one active, clean, writable API test station with no graphic objects,
modelling frames, controllers or transient objects. A separate Save As precedes
scene edits, preserving the original file. Mode `new` first uses `create-test`,
then Save As. Host-created and intermediate empty station files are preserved.
Neither mode opens a saved station or starts a controller.

Every object has `key`, `kind`, and `pose`. `pose` requires `reference`,
`translation`, `rotation`, with three finite numbers each, absolute values <=10000.
World forbids `frame`. Reference `frame` requires `frame` naming an **earlier**
modelling-frame key. Frames may reference earlier frames; cycles/forward references
are rejected. Rotation follows the API's Euler ZYX `[x,y,z]` radians convention.
References are evaluated once, with all objects stored at the station root.
Moving a reference later does not move previously placed objects.

Object-specific fields:

- `frame`: `name`.
- `robot`: `model` (exact catalog string), with a World pose only. No `name`, TCP,
  controller creation or joint setting in this version.
- `box`: `name`, `size` (three positive numbers, each <=100 m).
- `cylinder`: `name`, positive `radius` and `height` <=100 m; origin at base centre.
- `sphere`: `name`, positive `radius` <=100 m; origin at centre.
- `cad`: `name`, `sourceFile`, `sha256`, `scaleFactor`, `expectedLocalBounds`.

CAD follows [the SAT import contract](cad-import.md): trusted ASCII-stem `.sat`
filename, SHA-256, 1–32 MiB, no links/junctions, explicit uniform scale 1e-6–1e6.
`expectedLocalBounds:{"min":[...],"max":[...]}` describes the expected bounds in
metres **after SDK conversion and explicit scaling**. Bounds must be supplied from
trusted CAD dimensions, not guessed from its filename. All CAD files and model
catalog entries are checked before the first POST; the server checks again at
execution. Keep inputs available until the build completes.

Any Part kind may also supply `expectedWorldBounds` with `min`/`max` to assert
specific final World bounds. Bound vectors are finite, ordered, absolute <=10000 m.
Box geometry starts at local `[0,0,0]`; see [primitives](primitives.md) for other
shape origins. Frame-relative Parts are first created at World identity and then
placed by ID; an interrupted build can leave that intermediate state.

## Execution and recovery

The plan fixes IDs for create, Save As, object creation/placement and final save.
Exact route/body is persisted with the existing [protocol-2 client](powershell-client.md)
before POST. Each step waits for terminal `done`, with `outcomeUncertain:false`,
before its result supplies IDs to later steps. A per-directory exclusive process
lock prevents concurrent execution of the same build. API serialization does not
prevent manual edits or another build; do not edit the station during a build.

On a later invocation, a step with an attempt marker is **GET-polled by its original
ID, never POSTed again**. Confirmed done steps reconstruct the symbolic-ID map.
Before further mutations, actual completed objects and host preconditions are
checked. An unattempted, persisted intent can be sent with its original exact body.
A failed job, uncertainty, missing/unavailable job, admission rejection or changed
intent stops the build. Even admission rejection is not automatically retried.
Timeout does not cancel native work. No new IDs, cleanup, rollback of earlier
steps, project closing or automatic restart recovery are issued. Keep the directory
and inspect the retained ID and `/api/jobs/{id}/state` before deciding recovery.

Host checks require protocol 2, available journal for writes, the same station ID
AND file, one unprotected writable Station, zero controllers/transient objects,
and inactive simulator at time zero. After a confirmed robot import, the guard also
allows its exact nonactive read-only `GraphicComponentLibrary` project. Its path
must match the selected catalog model under the host's per-user ABB package root,
derived from the host-reported TestStations directory, using the existing
`<package>/RobotStudio/LibraryComponents/<file>.rslib` layout. This does not rely
on the client's possibly redirected LOCALAPPDATA. No other project, writable
library, foreign model/path, or duplicate library project is allowed. Before a
confirmed robot import, no library exception applies. On saved-build reinspection
the specification and retained robot binding identify the allowed dependency;
no job lookup is needed. A reopened station may also have no library project.

ABB can report `isDirty:true` on this read-only dependency. That flag does not
authorize saving, closing or discarding its state: the builder does none of these.
It only saves the target Station. Earlier routes keep their own checks. The
builder adds no generic SDK/command execution, VC, RAPID, motor, simulation,
attachment, gripper-signal or synchronization operations.

## Verification and result

Completed objects are read through `GET /api/objects/{id}` before subsequent
mutations, and the complete scene is checked **before final save**. Verification
compares station/file, root parent, type, requested name, World position and rotation
matrix with 1e-7 absolute tolerance. Rotation matrices account for equivalent Euler
representations. Parts require geometry and available local/World bounds.

Box and CAD local bounds match the requested dimensions or declared CAD bounds
within 1e-7 m. The independent 2026-12-07 test observed that a correctly created
sphere of radius 0.025 m reports radial AABB extents of 0.02491461181640625 m and
0.024829515457153322 m. Comparing these observations to ideal radius with the pose
tolerance rejects a valid created object. The SDK's internal approximation cause
and a universal precision guarantee have not been established by that observation.

For `sphere` on all local axes and `cylinder` on local X/Y only, the builder uses a
separate **client acceptance policy**: each AABB face may lie inward from the ideal
radial envelope by at most **1% of the requested radius + 1e-7 m**. Outward deviation
is limited to 1e-7 m. Cylinder Z base/height, box/CAD dimensions, and every position
and rotation retain 1e-7 absolute tolerance. Bounds must remain finite and ordered.
This detects missing/grossly incorrect geometry; AABB within this allowance does
not prove an exact solid radius or ABB kernel accuracy. In particular this is not
a measured cylinder SDK precision guarantee: cylinder live acceptance remains
separate. Explicit `expectedWorldBounds` is still compared at 1e-7 m.

Box World bounds match transformed corners. Other World bounds must be finite/
ordered and lie within the transformed expected local envelope; this does not
assert exact tight bounds of curved or arbitrary CAD geometry. Robot geometry/link
correctness and dimensions are not
inferred from its catalog entry: only its root type and World pose are verified.
The complete inventory also rejects unexpected root graphic objects and frames.

Final save must finish clean. `result.json` includes name-to-ID `bindings`, actual
object snapshots, station path, saved SHA-256, saved/verified flags, the applied
`verificationPolicy` (absolute tolerance, curved radial inward relative tolerance,
and outward tolerance), and explicit
`collisionChecked:false`, `motionStarted:false`, `reopenedVerified:false`.
SHA reading uses shared read/write/delete access compatible with the host's file
handle. A sequence of reads and a hash is not an atomic snapshot against external
editing. No collision clearance, tool suitability or cycle performance is implied.

After ordinary host reopening of the saved station, re-inspect without POST,
original CAD files or any job lookups:

```powershell
./scripts/Build-Station.ps1 -RunDirectory D:/tuke_work/RoboStud/test_core_api/my-new-build -VerifyOnly
```

This compares live objects and clean station/file against the retained specification
and saved hash. It cannot itself establish that a reopen occurred; the caller must
record that host action separately. An already completed build also takes this
read-only path on repeat invocation. Changed saved bytes or poses fail verification;
the builder does not repair them automatically.

Offline checks: `./tests/Test-StationBuilder.ps1` and
`./tests/Test-ProtocolClient.ps1`. These use simulated HTTP/model outcomes; a live
build and a host reopen are separate acceptance checks.

Regression coverage includes the real read-only/dirty library inventory shape,
robot-first continuation with retained IDs, rejection of foreign/writable/active/
duplicate projects (including a different station copy with the same station ID),
the observed sphere bounds above, a synthetic approximate-cylinder case and
negative checks for missing radial extent, oversize, invalid bounds and wrong height.
The fixes change client validation only. Existing plans/intents keep their exact
IDs and JSON; neither they nor the add-in DLL need migration or replacement.
