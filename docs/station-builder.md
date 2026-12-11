# Static station builder

The PowerShell builder composes the existing HTTP operations into one reproducible
static scene build. An agent translates a user's request into the specification;
the builder validates and executes that specification. It does not interpret prose,
choose missing engineering dimensions, or provide a new HTTP mega-operation.
API Core owns this client contract; RobotStudio's live model and saved file remain
authoritative. The orchestration remains client-side. Curved-primitive validation
requires an accepted add-in exposing `primitiveInspectionVersion:2`; box/CAD-only
builds and catalog expansion can use the earlier protocol-2 add-in.

**Curved acceptance is currently blocked.** Independent testing of 01c6502 found
~30.15 ppm Volume error for SupportA against a 1 ppm criterion, and a clean to
dirty transition during GET. CAD inspection remains disabled (capability 0).
Policy 3 stages an SDK `PrimitiveSize` criterion in the client, without activating
any CAD reader. Its component semantics and read-only behavior still require
independent native acceptance. Cylinder/sphere builds stop before POST with both
capability 0 and the rejected physical-property capability 1. Box/CAD/frame/catalog
scenarios remain available. Direct creation is separate from builder acceptance.

Specification version 1 describes explicit objects. Version 2 adds reusable local
component catalogs and placement relative to named local anchors, expanded into
the same operations before execution. See the [component catalog guide](component-catalog.md)
and `docs/examples/catalog-station.json`. Existing version-1 plans remain unchanged.
Both specification versions optionally declare static Part attachments, described
below. Version-2 builder orchestration passed the limited native scenario recorded
below; the underlying API operations have separate acceptance in [objects](objects.md).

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

### Static Part attachments

Add an optional top-level field to an inline or catalog specification:

```json
"attachments": [
  {"key":"tableProduct","parent":"table","child":"product","mode":"keepWorld"}
]
```

Keys identify links in a separate namespace from object keys. They use the same
1-48 character ASCII identifier pattern and are unique ignoring case. Parent and
child are exact case-sensitive object keys; both must expand to Parts (box,
cylinder, sphere or CAD), not robots or frames. Up to 63 links are supported for
the existing 64-object limit. Self-links, cycles, second parents, duplicate link
keys, unknown fields and nulls fail local preparation. An explicitly empty array
requests verification of an empty attachment inventory.

Builder mode is explicitly `keepWorld`; `mount` and offset fields are rejected.
Specify the desired final object poses, including catalog-anchor placement, on
the objects. All creation/placement steps run first. Then each link, in array order,
gets its own fixed `attachment.<key>.create` step and retained protocol-2 intent for
`POST /api/attachments`, before final save. Creating the links preserves all final
World poses. The API's individual mount/detach/assembly-placement operations remain
available separately; the builder does not detach, repair or move a linked assembly.

Such plans require `GET /api/status.staticAttachmentVersion == 1` before any POST,
including station creation. The accepted 43d73a0 DLL predates this status field;
update the add-in safely before testing this orchestration. Curved Parts additionally
retain the separate, currently unavailable PrimitiveSize capability requirement.
Catalog expansion copies the attachment specification only after all objects are
expanded, and pins it in the existing source/catalog/expanded specification hashes.

Before each new POST, the builder reads the current attachment inventory and checks
it against the links already acknowledged by retained job results. Before save and
during VerifyOnly, the inventory must contain exactly the complete saved link set:
matching unique GUIDs, endpoints, apiManaged=true, metre/radian units and SDK offsets
relative to attachmentParent. Expected offsets are computed from the specified final
World poses (inverse parent times child); translation and rotation-matrix elements
use 1e-7 absolute tolerance. Missing, foreign, extra, duplicate or altered bindings
stop the build without automatic repair. Object World poses remain independently
verified. Attempted steps resume through Receive-RsApiJob only, retaining the exact
original ID/body even after lost responses; attachment creation is never resubmitted.

New results include `attachmentBindings` (link key to attachment GUID), `attachments`
(actual snapshots) and `attachmentVerificationPolicy` version 1. Read-only inspection
uses these saved IDs and fresh GETs, without job lookups or mutation. Plans/results
without the optional field retain their previous steps, request JSON and result
shape; no attachment GET or new capability is required for them. Existing plan files
are not migrated or rewritten. Older clients reject the new field during strict
parsing; use the updated builder for attachment specifications.

Independent native acceptance of `2915b38` on December 11, 2026 passed a version-2
catalog/anchor build with four box Parts and two keepWorld links. All nine fixed
steps ran once; object/link IDs, dimensions, poses and offsets matched independent
GET checks. Completed repeat and VerifyOnly remained read-only with no new attempts.
The saved hash and bindings persisted after closing the clean host and launching
RobotStudio with the exact station file as its command-line argument. VerifyOnly
and repeated clean GET sequences passed after that host CLI reopen. This did not
exercise UI File Open, HTTP station/open or initializeHost.

The final report `report-builder-attachments-independent-2026-12-11-2915b38-final.md`
and original evidence remain outside the repository in `test_core_api`; the final
report supersedes the earlier blocked conclusion without replacing that artifact.
CLI startup emitted an AgX diagnostic about missing `cfg/settings.cfg`. Its cause
and physics-simulator impact were not investigated; static verification passed.
Native version-1 attachment builds, interrupted-step recovery and negative builder
cases were not run in this acceptance; their existing checks remain offline mocks.
No controller, physics, collision, IK or motion acceptance is implied. The reported
final application state is historical and must be inspected afresh before live work.

### Object verification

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

The 2026-12-08 independent test also found inward deviation of 1.51922% radius
for a correctly admitted cylinder of radius 0.035 m; radius 0.03 m differed by
0.27962%. The previous 1% policy rejected the former. It is superseded, rather
than repeatedly increasing a percentage based on individual observations.

The suspended policy 2 compared CAD Volume/SurfaceArea with analytic formulas at
1e-6 relative tolerance. The reported SupportA Volume failed it; no justified SDK
mass-property accuracy bound was established. Policy 3 uses CAD primitive
dimensions instead. It does not relax that physical tolerance or infer dimensions
from mass properties or graphical bounds.

The **candidate** capability-2 `primitive` representation requires `available:true`,
`bodyCount:1`, matching `kind`, identity Body `pose` relative to `part`,
`dimensionSource:"SdkPrimitiveSize"`, and `size`, the unmodified public
`Body.PrimitiveSize` vector. Units are `size:"m"`, `translation:"m"`, `angles:"rad"`.
For a cylinder, size must match `[radius,radius,height]`; for a sphere,
`[radius,0,0]`. Both cylinder radii are checked to reject elliptical cylinders.
Positive components use 1e-9 relative comparison with no absolute floor; unused
sphere components must be exactly zero. This is a numeric comparison policy for
stored SDK dimensions, not a CAD-kernel physical accuracy guarantee.

ABB documents `PrimitiveSize` as dimensions for known primitives, and says
`PrimitiveType` becomes Unknown after import/modification in the
[Body reference](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Body.html).
Metadata/IL inspection of the installed SDK 26.3.11844.1 on December 9, 2026 showed
that `Body.PrimitiveSize` delegates to `GetBodyPrimitiveSize`, which reads a native
vector attribute. The cylinder factory supplies its two radii and height to
`SetPrimitiveAttributes`; the sphere factory supplies radius and two zeros.
Only public Body APIs are proposed for integration; no private SDK method was
invoked. These implementation observations need native confirmation and do not
establish a contract for other SDK versions or persistence after reopen.

The graphical radial AABB must be finite, ordered, noncollapsed, straddle zero,
and stay inside the analytic envelope (1e-7 m outward numeric tolerance). Its
inward deviation is no longer treated as a measured radius. Cylinder Z base/height,
box/CAD dimensions, and every Part position/rotation retain 1e-7 absolute tolerance.
Explicit `expectedWorldBounds` is still compared at 1e-7 m.

This depends on SDK-maintained CAD primitive metadata, not a successful creation
job or custom Part attributes copied from the request. Missing/unknown/modified/
multiple bodies, invalid sizes, wrong source/units/kind, or nonidentity Body pose
fail verification. The disabled GET implementation still returns unavailable;
this change does not add the candidate representation to a running API.

Before a new or resumed build containing curved primitives, the assets preflight
checks `GET /api/status.primitiveInspectionVersion == 2`. The current add-in and
the old capability-1 reader fail this check **before any POST**. Capability 2 must
not be advertised until native acceptance establishes dimension mapping,
Unknown after geometry modification, reopen persistence and read-only behavior.
In particular, IL inspection found that first `Bodies[index]` access can reach
`BodyDefinition.GetBody`, create a Body wrapper and register an
`AddBodyInstanceChange`. This is a candidate explanation of the dirty observation,
not an isolated native root cause. Merely replacing Volume with PrimitiveSize
does not solve it. Do not suppress undo tracking, reset IsDirty or re-enable the
reader on this evidence alone. An unavailable primitive after reopening also
stops verification; no fallback or shape recreation is provided.

Box World bounds match transformed corners. Other World bounds must be finite/
ordered and lie within the transformed expected local envelope; this does not
assert exact tight bounds of curved or arbitrary CAD geometry. Robot geometry/link
correctness and dimensions are not
inferred from its catalog entry: only its root type and World pose are verified.
The complete inventory also rejects unexpected root graphic objects and frames.

Final save must finish clean. `result.json` includes name-to-ID `bindings`, actual
object snapshots, station path, saved SHA-256, saved/verified flags, the applied
`verificationPolicy` (version 3, absolute/dimension relative tolerances, analytic
envelope and required primitive inspection version), and explicit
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
the observed sphere/SupportA bounds with synthetic CAD dimensions and negative
checks for wrong radii/height/kind/units/source/body pose/count, missing/invalid
sizes, tiny wrong radii, oversize/collapsed/invalid bounds, wrong axial bounds and
capability 0/1 rejection before POST. The reported SupportA Volume is included to
ensure it is not used as a dimension criterion. Actual PrimitiveSize values and
their persistence/read-only behavior still need testing. Existing plans/intents
keep their exact IDs and JSON; their files and historical results are not rewritten. Verification
returns the current policy even for a result originally recorded under the old one.
